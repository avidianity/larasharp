namespace Larasharp.Framework.Http.Idempotency;

/// <summary>A response kept for an idempotency key.</summary>
internal sealed record StoredResponse(int Status, string? ContentType, string? Location, byte[] Body, bool FrameworkError = false, string? RetryAfter = null);
