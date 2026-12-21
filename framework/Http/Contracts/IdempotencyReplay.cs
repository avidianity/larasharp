namespace Larasharp.Framework.Http.Contracts;

/// <summary>The key already has a completed response for the same request fingerprint.</summary>
public sealed record IdempotencyReplay(StoredResponse Response) : IdempotencyClaim;
