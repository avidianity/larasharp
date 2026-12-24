namespace Larasharp.Framework.Authentication;

/// <summary>Binds a token to the isolation scope that issued it. A token without the claim belongs to work without a scope.</summary>
internal static class JwtScopeClaim
{
    internal const string Name = "larasharp:scope";

    /// <summary>Adds the claim of <paramref name="scope"/>, and rejects claims that name another scope.</summary>
    internal static void Write(Dictionary<string, object?> claims, string? scope)
    {
        if (claims.TryGetValue(Name, out var supplied) && !Equals(supplied, scope))
            throw new InvalidOperationException($"The claim '{Name}' is reserved. The framework sets it from the current isolation scope.");

        if (scope is null)
            claims.Remove(Name);
        else
            claims[Name] = scope;
    }

    internal static bool Matches(IReadOnlyDictionary<string, object?> claims, string? scope) =>
        claims.TryGetValue(Name, out var issued) ? issued is string text && text == scope : scope is null;
}
