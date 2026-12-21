namespace Larasharp.Framework.Http.Contracts;

/// <summary>A response kept for an idempotency key.</summary>
public sealed record StoredResponse(
    int Status,
    string? ContentType,
    string? Location,
    ReadOnlyMemory<byte> Body,
    bool FrameworkError = false,
    string? RetryAfter = null);
