namespace Larasharp.Framework.Authentication;

/// <summary>
/// The place that keeps the revoked tokens. Each token names it, so a token whose revocation would be somewhere else is refused.
/// Nothing registers a place by default, and the tokens then have no such claim.
/// </summary>
/// <param name="Name">The name in the signed claim. Another place needs another name.</param>
internal sealed record JwtRevocationPlace(string Name);
