namespace Larasharp.Framework.Http.Contracts;

/// <summary>The key is already in use for a different request fingerprint.</summary>
public sealed record IdempotencyMismatch : IdempotencyClaim;
