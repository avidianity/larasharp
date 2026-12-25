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
    internal static void Write(Dictionary<string, object?> claims, string? scope, string? place)
    {
        Write(claims, Scope, scope, "the current isolation scope");
        Write(claims, Revocations, place, "the place that keeps the revoked tokens");
    }

    internal static bool Match(IReadOnlyDictionary<string, object?> claims, string? scope, string? place) =>
        Matches(claims, Scope, scope) && Matches(claims, Revocations, place);

    /// <summary>Returns the scope that issued a token, or null when another place keeps its revocation.</summary>
    internal static string? FindScope(IReadOnlyDictionary<string, object?> claims, string? place) =>
        Matches(claims, Revocations, place) ? ReadScope(claims) : null;

    /// <summary>Returns the scope that a token names, whoever keeps its revocation.</summary>
    internal static string? ReadScope(IReadOnlyDictionary<string, object?> claims) => claims.GetValueOrDefault(Scope) as string;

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
