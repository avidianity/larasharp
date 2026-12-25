using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>Reads the scope of the access tokens that the <c>oauth</c> guard accepts.</summary>
internal sealed class AccessTokenScopeReader(AccessTokenIssuer issuer) : IScopeTokenReader
{
    public string? FindScope(string token) => issuer.FindScope(token);
}
