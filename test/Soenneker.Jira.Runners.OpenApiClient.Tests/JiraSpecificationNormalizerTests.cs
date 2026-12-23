using Soenneker.Utils.Path;
using Soenneker.Utils.Directory.Abstract;
using Soenneker.Utils.MemoryStream;
using Microsoft.Extensions.Logging.Abstractions;
using Soenneker.Utils.File.Abstract;
using System;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Soenneker.Jira.Runners.OpenApiClient.Utils;

namespace Soenneker.Jira.Runners.OpenApiClient.Tests;

public sealed class JiraSpecificationNormalizerTests
{
    private static readonly IDirectoryUtil _directories = new Soenneker.Utils.Directory.DirectoryUtil(new PathUtil(), NullLogger<Soenneker.Utils.Directory.DirectoryUtil>.Instance);

    private static readonly IFileUtil _files = new Soenneker.Utils.File.FileUtil(NullLogger<Soenneker.Utils.File.FileUtil>.Instance, new MemoryStreamUtil());

    [Test]
    public async Task PreservesOperationsAndRenamesPathParameters()
    {
        string folder = Path.Combine(Path.GetTempPath(), "jira-normalizer-" + Guid.NewGuid().ToString("N"));
        await _directories.Create(folder);
        try
        {
            string source = Path.Combine(folder, "source.json");
            string target = Path.Combine(folder, "normalized.json");
            await _files.Write(source, """
                {"paths":{
                  "/rest/api/3/field/{fieldId}":{"put":{"operationId":"updateField"}},
                  "/rest/api/3/field/{id}":{"delete":{"operationId":"deleteField","parameters":[{"in":"path","name":"id"},{"in":"query","name":"id"}]}}
                }}
                """);
            await JiraSpecificationNormalizer.Normalize(source, target);
            JsonNode document = JsonNode.Parse(await _files.Read(target))!;
            JsonNode path = document["paths"]!["/rest/api/3/field/{fieldId}"]!;
            if (document["paths"]!.AsObject().Count != 1 || path["put"]!["operationId"]!.ToString() != "updateField" ||
                path["delete"]!["operationId"]!.ToString() != "deleteField" ||
                path["delete"]!["parameters"]![0]!["name"]!.ToString() != "fieldId" ||
                path["delete"]!["parameters"]![1]!["name"]!.ToString() != "id")
                throw new Exception("Path normalization dropped or changed an operation or parameter.");
        }
        finally { await _directories.Delete(folder); }
    }

    [Test]
    public async Task NormalizesUnicodeSpecificationsInPlace()
    {
        string file = Path.GetTempFileName();
        try
        {
            foreach (var encoding in new[] { System.Text.Encoding.Unicode, System.Text.Encoding.BigEndianUnicode, System.Text.Encoding.UTF32 })
            {
                await File.WriteAllTextAsync(file, """{"paths":{},"title":"東京"}""", encoding);
                await JiraSpecificationNormalizer.Normalize(file, file);
                if (JsonNode.Parse(await _files.ReadToBytes(file))!["title"]!.ToString() != "東京")
                    throw new Exception("The title was not preserved.");
            }
        }
        finally { await _files.Delete(file); }
    }

    [Test]
    public async Task RejectsConflictingOperations()
    {
        string folder = Path.Combine(Path.GetTempPath(), "jira-normalizer-" + Guid.NewGuid().ToString("N"));
        await _directories.Create(folder);
        try
        {
            string source = Path.Combine(folder, "source.json");
            await _files.Write(source, """
                {"paths":{
                  "/rest/api/3/field/{fieldId}":{"delete":{"operationId":"first"}},
                  "/rest/api/3/field/{id}":{"delete":{"operationId":"second"}}
                }}
                """);
            try { await JiraSpecificationNormalizer.Normalize(source, Path.Combine(folder, "output.json")); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Conflicting operations were silently merged.");
        }
        finally { await _directories.Delete(folder); }
    }
}
