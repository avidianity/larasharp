namespace Larasharp.Framework.Http.Contracts;

/// <summary>The caller owns the key and must run the action, then settle the claim.</summary>
public sealed record IdempotencyOwner(string Key, string Fingerprint, Guid Token) : IdempotencyClaim;
