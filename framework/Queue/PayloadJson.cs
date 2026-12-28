using Larasharp.Framework.Queue.Contracts;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Queue;

/// <summary>Encodes and decodes stored job payloads.</summary>
public static class PayloadJson
{
    /// <summary>Defines the JSON format shared by queue drivers.</summary>
    internal static JsonSerializerOptions Options => PayloadContext.Default.Options;

    /// <summary>Writes a job payload to JSON.</summary>
    public static string Write(JobPayload payload) => JsonSerializer.Serialize(payload, PayloadContext.Default.JobPayload);

    /// <summary>Reads a job payload from JSON.</summary>
    public static JobPayload Read(string json) =>
        JsonSerializer.Deserialize(json, PayloadContext.Default.JobPayload) ?? throw new JsonException("Empty job payload.");

    internal static bool SameEntry(FailedJob stored, FailedJob logged) =>
        stored.Connection == logged.Connection
        && stored.Queue == logged.Queue
        && stored.Exception == logged.Exception
        && stored.FailedAt == logged.FailedAt
        && PayloadJson.Write(stored.Payload) == PayloadJson.Write(logged.Payload);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, GenerationMode = JsonSourceGenerationMode.Metadata,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(JobPayload))]
internal sealed partial class PayloadContext : JsonSerializerContext;
