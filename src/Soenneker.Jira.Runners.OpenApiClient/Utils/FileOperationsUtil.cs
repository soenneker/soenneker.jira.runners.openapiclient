using Soenneker.Utils.Directory.Abstract;
using Soenneker.OpenApi.Fixer.Abstract;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Soenneker.Extensions.String;
using Soenneker.Git.Util.Abstract;
using Soenneker.Jira.Runners.OpenApiClient.Utils.Abstract;
using Soenneker.Utils.Dotnet.Abstract;
using Soenneker.Utils.Environment;

using System;
using System.IO;

using System.Threading;
using System.Threading.Tasks;
using Soenneker.Extensions.ValueTask;
using Soenneker.Kiota.Util.Abstract;

using Soenneker.Utils.File.Abstract;
using Soenneker.Utils.File.Download.Abstract;
using Soenneker.Utils.Yaml.Abstract;

namespace Soenneker.Jira.Runners.OpenApiClient.Utils;
public sealed class FileOperationsUtil : IFileOperationsUtil
{
    private readonly ILogger<FileOperationsUtil> _logger;
    private readonly IConfiguration _configuration;
    private readonly IGitUtil _gitUtil;
    private readonly IDotnetUtil _dotnetUtil;
    private readonly IKiotaUtil _kiotaUtil;
    private readonly IOpenApiFixer _openApiFixer;

    private readonly IFileDownloadUtil _fileDownloadUtil;
    private readonly IFileUtil _fileUtil;
    private readonly IDirectoryUtil _directoryUtil;

    private readonly IYamlUtil _yamlUtil;

    public FileOperationsUtil(ILogger<FileOperationsUtil> logger, IConfiguration configuration, IGitUtil gitUtil, IDotnetUtil dotnetUtil,
        IFileDownloadUtil fileDownloadUtil, IFileUtil fileUtil, IDirectoryUtil directoryUtil, IKiotaUtil kiotaUtil, IOpenApiFixer openApiFixer,
        IYamlUtil yamlUtil)
    {
        _logger = logger;
        _configuration = configuration;
        _gitUtil = gitUtil;
        _dotnetUtil = dotnetUtil;
        _kiotaUtil = kiotaUtil;
        _openApiFixer = openApiFixer;

        _fileDownloadUtil = fileDownloadUtil;
        _fileUtil = fileUtil;
        _directoryUtil = directoryUtil;

        _yamlUtil = yamlUtil;
    }

    public async ValueTask Process(CancellationToken cancellationToken = default)
    {
        string? localDirectory = _configuration["Jira:LocalRepositoryPath"];
        string gitDirectory = localDirectory == null ? await _gitUtil.CloneToTempDirectory($"https://github.com/soenneker/{Constants.Library.ToLowerInvariantFast()}", cancellationToken: cancellationToken) : Path.GetFullPath(localDirectory);

        if (!await _fileUtil.Exists(Path.Combine(gitDirectory, "src", Constants.Library, Constants.Library + ".csproj"), cancellationToken))
            throw new InvalidOperationException("The target directory is not a Jira client repository.");

        string targetFilePath = Path.Combine(gitDirectory, "openapi.json");

        await _fileUtil.DeleteIfExists(targetFilePath, cancellationToken: cancellationToken);

        string openApiDocumentUrl = _configuration["Jira:ClientGenerationUrl"] ?? "https://developer.atlassian.com/cloud/jira/platform/swagger-v3.v3.json";

        string? filePath = await _fileDownloadUtil.Download(openApiDocumentUrl,
            targetFilePath, fileExtension: ".json", cancellationToken: cancellationToken);

        if (filePath == null)
            throw new InvalidOperationException("Jira OpenAPI document download failed.");

        if (!await StartsWithJsonContainer(filePath, cancellationToken))
        {
            string convertedFilePath = Path.Combine(gitDirectory, "openapi.converted.json");
            await _fileUtil.DeleteIfExists(convertedFilePath, cancellationToken: cancellationToken);
            await _yamlUtil.SaveAsJson(filePath, convertedFilePath, cancellationToken: cancellationToken);
            filePath = convertedFilePath;
        }

        string normalizedFilePath = Path.Combine(gitDirectory, "openapi.normalized.json");
        await JiraSpecificationNormalizer.Normalize(filePath, normalizedFilePath, cancellationToken);

        string fixedFilePath = Path.Combine(gitDirectory, "openapi.fixed.json");
        await _openApiFixer.Fix(normalizedFilePath, fixedFilePath, cancellationToken);

        await _kiotaUtil.EnsureInstalled(cancellationToken);

        string srcDirectory = Path.Combine(gitDirectory, "src", Constants.Library);

        await DeleteAllExceptCsproj(srcDirectory, cancellationToken);

        await _kiotaUtil.Generate(fixedFilePath, "JiraOpenApiClient", Constants.Library, gitDirectory, cancellationToken).NoSync();

        await _openApiFixer.SanitizeGeneratedEnumMembers(srcDirectory, cancellationToken);
        await JiraGeneratedDocumentation.Fix(srcDirectory, _fileUtil, _directoryUtil, cancellationToken);

        await BuildAndPush(gitDirectory, cancellationToken).NoSync();
    }

    private async ValueTask DeleteAllExceptCsproj(string directoryPath, CancellationToken cancellationToken = default)
    {
        // Only generated source is replaced; retain project files and build assets.
        foreach (string file in await _directoryUtil.GetFilesByExtension(directoryPath, ".cs", true, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(directoryPath, file);
            if (relative.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;

            await _fileUtil.Delete(file, cancellationToken: cancellationToken);
        }

        string lockFile = Path.Combine(directoryPath, "kiota-lock.json");
        await _fileUtil.DeleteIfExists(lockFile, cancellationToken: cancellationToken);
    }
    private async ValueTask<bool> StartsWithJsonContainer(string path, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(_fileUtil.OpenRead(path, log: false));
        var buffer = new char[128];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) != 0)
        {
            ReadOnlySpan<char> text = buffer.AsSpan(0, count).TrimStart();
            if (!text.IsEmpty)
                return text[0] is '{' or '[';
        }

        return false;
    }

    private async ValueTask BuildAndPush(string gitDirectory, CancellationToken cancellationToken)
    {
        string projFilePath = Path.Combine(gitDirectory, "src", Constants.Library, $"{Constants.Library}.csproj");

        bool successful = await _dotnetUtil.Build(projFilePath, true, "Release", restore: true, cancellationToken: cancellationToken);

        if (!successful)
        {
            throw new InvalidOperationException("The regenerated Jira client did not build.");
        }

        bool shouldPush = bool.TryParse(_configuration["Jira:PushChanges"], out bool pushChanges)
            ? pushChanges : _configuration["Jira:LocalRepositoryPath"] == null;
        if (!shouldPush)
            return;

        string gitHubToken = EnvironmentUtil.GetVariableStrict("GH__TOKEN");
        string name = EnvironmentUtil.GetVariableStrict("GIT__NAME");
        string email = EnvironmentUtil.GetVariableStrict("GIT__EMAIL");

        await _gitUtil.CommitAndPush(gitDirectory, "Automated update", gitHubToken, name, email, cancellationToken);
    }
}




