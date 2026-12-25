using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>Reads the scope of the access tokens that the <c>oauth</c> guard accepts.</summary>
/// <remarks>The issuer resolves on use, because an application can have no signing key yet.</remarks>
internal sealed class AccessTokenScopeReader(OAuthOptions options, IServiceProvider services) : IScopeTokenReader
{
    public string? FindScope(string token) =>
        options.PrivateKey is { IsEmpty: false } ? services.GetRequiredService<AccessTokenIssuer>().FindScope(token) : null;
}
