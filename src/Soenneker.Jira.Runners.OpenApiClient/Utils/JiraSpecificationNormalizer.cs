using System;
using System.Buffers;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Soenneker.Jira.Runners.OpenApiClient.Utils;

/// <summary>Combines equivalent Jira path templates without dropping their operations.</summary>
public static class JiraSpecificationNormalizer
{
    public static async Task Normalize(string source, string destination, CancellationToken cancellationToken = default)
    {
        JsonNode document;
        int initialCapacity;
        await using (FileStream input = File.OpenRead(source))
        {
            // Keep the BOM detection previously provided by ReadAllTextAsync for UTF-16/32 inputs.
            // Leave room for indentation while bounding the initial allocation for large specifications.
            int size = (int)Math.Min(input.Length, 16 * 1024 * 1024);
            initialCapacity = Math.Max(256, size + size / 2);
            int first = input.ReadByte();
            input.Position = 0;
            JsonNode? parsed;
            if (first is 0 or 0xFF or 0xFE)
            {
                using var reader = new StreamReader(input);
                parsed = JsonNode.Parse(await reader.ReadToEndAsync(cancellationToken));
            }
            else
                parsed = await JsonNode.ParseAsync(input, cancellationToken: cancellationToken);
            document = parsed ?? throw new InvalidOperationException("The Jira specification is empty.");
        }

        JsonObject paths = document["paths"]?.AsObject()
            ?? throw new InvalidOperationException("The Jira specification has no paths.");

        Merge(paths, "/rest/api/3/field/{id}", "/rest/api/3/field/{fieldId}", "id", "fieldId");
        Merge(paths, "/rest/api/3/issuesecurityschemes/{schemeId}", "/rest/api/3/issuesecurityschemes/{id}", "schemeId", "id");
        Merge(paths, "/rest/api/3/notificationscheme/{notificationSchemeId}", "/rest/api/3/notificationscheme/{id}", "notificationSchemeId", "id");

        cancellationToken.ThrowIfCancellationRequested();
        var buffer = new ArrayBufferWriter<byte>(initialCapacity);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            document.WriteTo(writer);
        await File.WriteAllBytesAsync(destination, buffer.WrittenMemory, cancellationToken);
    }

    private static void Merge(JsonObject paths, string source, string destination, string oldName, string newName)
    {
        if (paths[source] is not JsonObject sourceItem || paths[destination] is not JsonObject destinationItem)
            return;

        for (int i = 0; i < sourceItem.Count; i++)
        {
            var member = sourceItem.GetAt(i);
            if (destinationItem.ContainsKey(member.Key))
                throw new InvalidOperationException($"Conflicting Jira path member {member.Key}: {source} and {destination}.");

            sourceItem.SetAt(i, null); // Detach the node without shifting the remaining members.
            RenamePathParameter(member.Value, oldName, newName);
            destinationItem.Add(member.Key, member.Value);
        }

        paths.Remove(source);
    }

    private static void RenamePathParameter(JsonNode? node, string oldName, string newName)
    {
        if (node is JsonObject obj)
        {
            if (obj["in"]?.ToString() == "path" && obj["name"]?.ToString() == oldName)
                obj["name"] = newName;

            foreach (var property in obj)
                RenamePathParameter(property.Value, oldName, newName);
        }
        else if (node is JsonArray array)
        {
            foreach (JsonNode? child in array)
                RenamePathParameter(child, oldName, newName);
        }
    }
}
