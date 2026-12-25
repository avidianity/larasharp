using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Authentication;

/// <summary>Reads the scope of the tokens that the <c>jwt</c> guard accepts. Another token service has its own claims, so it gives none.</summary>
internal sealed class JwtScopeReader(IJwtTokenService tokens) : IScopeTokenReader
{
    public string? FindScope(string token) => (tokens as JwtTokenService)?.FindScope(token);
}
