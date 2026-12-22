using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Larasharp.Framework.OpenApi;

/// <summary>
/// Generates the deterministic OpenAPI contract: object keys sorted, <c>required</c> lists sorted,
/// no server addresses, LF line endings and no build version, so the same routes always give the same bytes.
/// </summary>
public static class Contract
{
    /// <summary>The checked-in snapshot path, relative to the repository root.</summary>
    public static readonly string SnapshotPath = Path.Combine("contract", "openapi.json");

    /// <summary>The extension that names the build in a published document.</summary>
    public const string BuildVersionExtension = "x-build-version";

    private static readonly JsonSerializerOptions Writer = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Generates the canonical contract for the default configured OpenAPI document.</summary>
    public static Task<JsonObject> GenerateAsync(IServiceProvider services, CancellationToken cancellationToken = default) =>
        GenerateAsync(services, documentName: null, cancellationToken);

    /// <summary>Generates the canonical contract for a named OpenAPI document, or the default configured document when null.</summary>
    public static async Task<JsonObject> GenerateAsync(IServiceProvider services, string? documentName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var name = string.IsNullOrWhiteSpace(documentName)
            ? services.GetRequiredService<OpenApiSettings>().Name
            : documentName.Trim();
        var provider = services.GetRequiredKeyedService<IOpenApiDocumentProvider>(name);
        var options = services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<OpenApiOptions>>().Get(name);
        var document = await provider.GetOpenApiDocumentAsync(cancellationToken).ConfigureAwait(false);
        var json = await document.SerializeAsJsonAsync(options.OpenApiVersion, cancellationToken).ConfigureAwait(false);
        return (JsonObject)Canonical(JsonNode.Parse(json)!);
    }

    /// <summary>Returns the document as it is published by a build: the contract plus its build version.</summary>
    public static JsonObject Publish(JsonObject contract, string buildVersion)
    {
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(buildVersion);
        var published = (JsonObject)contract.DeepClone();
        var info = published["info"] as JsonObject ?? (JsonObject)(published["info"] = new JsonObject());
        info[BuildVersionExtension] = buildVersion;
        return published;
    }

    /// <summary>Serializes a document with sorted keys and LF line endings, ending in a newline.</summary>
    public static string Serialize(JsonNode document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Canonical(document).ToJsonString(Writer) + "\n";
    }

    /// <summary>Reads a contract file.</summary>
    public static JsonObject Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return JsonNode.Parse(File.ReadAllText(path)) as JsonObject
            ?? throw new InvalidDataException($"{path} is not a JSON object.");
    }

    /// <summary>Returns a copy with object keys, <c>required</c> lists and the document's tag list sorted ordinally.</summary>
    public static JsonNode Canonical(JsonNode node, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node switch
        {
            JsonObject value => new JsonObject(value
                .OrderBy(property => property.Key, StringComparer.Ordinal)
                .Select(property => KeyValuePair.Create(property.Key, property.Value is null ? null : Canonical(property.Value, property.Key)))),
            JsonArray list when name == "required" && list.All(item => item is null || (item is JsonValue value && value.TryGetValue<string>(out _))) => new JsonArray([.. list
                .Select(item => item?.GetValue<string>())
                .Order(StringComparer.Ordinal)
                .Select(item => (JsonNode?)JsonValue.Create(item))]),
            JsonArray list when name == "tags" && list.All(item => item is JsonObject) => new JsonArray([.. list
                .OrderBy(item => item!["name"]?.ToString(), StringComparer.Ordinal)
                .Select(item => Canonical(item!))]),
            JsonArray list => new JsonArray([.. list.Select(item => item is null ? null : Canonical(item))]),
            _ => node.DeepClone(),
        };
    }
}
