using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Queue;

/// <summary>Encodes and decodes stored job payloads.</summary>
public static class PayloadJson
{
    /// <summary>Defines the JSON format shared by queue drivers.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Writes a job payload to JSON.</summary>
    public static string Write(JobPayload payload) => JsonSerializer.Serialize(payload, Options);

    /// <summary>Reads a job payload from JSON.</summary>
    public static JobPayload Read(string json) =>
        JsonSerializer.Deserialize<JobPayload>(json, Options) ?? throw new JsonException("Empty job payload.");
}
