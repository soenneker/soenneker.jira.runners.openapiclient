using Soenneker.Utils.Directory.Abstract;
using Soenneker.Utils.File.Abstract;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Soenneker.Jira.Runners.OpenApiClient.Utils;

internal static partial class JiraGeneratedDocumentation
{
    [GeneratedRegex("cref=\"List<([^\"]+)>\"")]
    private static partial Regex ListReference();

    public static async Task Fix(string sourceDirectory, IFileUtil fileUtil, IDirectoryUtil directoryUtil, CancellationToken cancellationToken)
    {
        foreach (string file in await directoryUtil.GetFilesByExtension(sourceDirectory, ".cs", true, cancellationToken))
        {
            string relative = Path.GetRelativePath(sourceDirectory, file);
            if (relative.StartsWith("bin" + Path.DirectorySeparatorChar) || relative.StartsWith("obj" + Path.DirectorySeparatorChar))
                continue;

            string source = await fileUtil.Read(file, cancellationToken: cancellationToken);
            if (!source.Contains("cref=\"List<", System.StringComparison.Ordinal))
                continue;

            string updated = ListReference().Replace(source, "cref=\"System.Collections.Generic.List{$1}\"");
            if (updated != source)
                await fileUtil.Write(file, updated, cancellationToken: cancellationToken);
        }
    }
}
