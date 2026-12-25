namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Reads the isolation scope in a kind of access token, for packages that know nothing about tokens.</summary>
internal interface IScopeTokenReader
{
    /// <summary>
    /// Returns the scope that issued the token, or null.
    /// A token that is not valid, not of this kind, or issued without a scope gives null, so a caller learns no reason.
    /// </summary>
    string? FindScope(string token);
}
