namespace Larasharp.Framework.Http.Idempotency;

/// <summary>Marks a route that honors the <c>Idempotency-Key</c> header.</summary>
internal sealed record IdempotencyMetadata(bool Required);
