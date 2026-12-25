namespace Larasharp.Framework.Authentication;

/// <summary>
/// Binds a token to the isolation scope that issued it, and to the place that keeps its revocation.
/// A token without a claim belongs to work without a scope, or to an application that names no place.
/// </summary>
internal static class JwtBoundClaims
{
    private const string Scope = "larasharp:scope";
    private const string Revocations = "larasharp:revocations";

    /// <summary>Adds the claims, and rejects supplied claims with other values.</summary>
    internal static void Write(Dictionary<string, object?> claims, string? scope, JwtRevocationPlace? place)
    {
        Write(claims, Scope, scope, "the current isolation scope");
        Write(claims, Revocations, place?.Name, "the place that keeps the revoked tokens");
    }

    internal static bool Match(IReadOnlyDictionary<string, object?> claims, string? scope, JwtRevocationPlace? place) =>
        Matches(claims, Scope, scope) && Matches(claims, Revocations, place?.Name);

    /// <summary>Returns the scope that issued a token, or null when another place keeps its revocation.</summary>
    internal static string? FindScope(IReadOnlyDictionary<string, object?> claims, JwtRevocationPlace? place) =>
        Matches(claims, Revocations, place?.Name) ? claims.GetValueOrDefault(Scope) as string : null;

    private static void Write(Dictionary<string, object?> claims, string name, string? value, string source)
    {
        if (claims.TryGetValue(name, out var supplied) && !Equals(supplied, value))
            throw new InvalidOperationException($"The claim '{name}' is reserved. The framework sets it from {source}.");

        if (value is null)
            claims.Remove(name);
        else
            claims[name] = value;
    }

    private static bool Matches(IReadOnlyDictionary<string, object?> claims, string name, string? value) =>
        claims.TryGetValue(name, out var issued) ? issued is string text && text == value : value is null;
}
