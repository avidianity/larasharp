using Larasharp.Framework.Http.Contracts;
using System.Text.Json;

namespace Larasharp.Framework.Http.Idempotency;

internal static partial class HttpIdempotencyCodec
{
    internal sealed record DecodedEntry(string Fingerprint, StoredResponse? Response);

    private sealed record StoredPayload(
        int Status,
        string? ContentType,
        string? Location,
        byte[] Body,
        bool FrameworkError,
        string? RetryAfter);

    private sealed record WireEntry(string Fingerprint, Guid Token, StoredPayload? Response);
    [System.Text.Json.Serialization.JsonSerializable(typeof(WireEntry))]
    private sealed partial class WireJson : System.Text.Json.Serialization.JsonSerializerContext;

    public static string Encode(IdempotencyOwner owner, StoredResponse? response) =>
        JsonSerializer.Serialize(new WireEntry(owner.Fingerprint, owner.Token, response is null ? null : FromResponse(response)), WireJson.Default.WireEntry);

    public static DecodedEntry Decode(string raw)
    {
        var entry = JsonSerializer.Deserialize(raw, WireJson.Default.WireEntry)!;
        return new DecodedEntry(entry.Fingerprint, entry.Response is null ? null : ToResponse(entry.Response));
    }

    private static StoredPayload FromResponse(StoredResponse response) =>
        new(response.Status, response.ContentType, response.Location, response.Body.ToArray(), response.FrameworkError, response.RetryAfter);

    private static StoredResponse ToResponse(StoredPayload payload) =>
        new(payload.Status, payload.ContentType, payload.Location, payload.Body, payload.FrameworkError, payload.RetryAfter);
}
