using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Queue;

internal static class PayloadJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Write(JobPayload payload) => JsonSerializer.Serialize(payload, Options);

    public static JobPayload Read(string json) =>
        JsonSerializer.Deserialize<JobPayload>(json, Options) ?? throw new JsonException("Empty job payload.");
}
