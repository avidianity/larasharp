using Larasharp.Framework.OAuth.Tokens;
using Larasharp.Tests.Support.Tenancy;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>The access tokens that a tenant gave to one of its users, one of each kind.</summary>
/// <param name="Jwt">The token of the JWT guard.</param>
/// <param name="OAuth">The token of the OAuth server.</param>
internal sealed record IssuedTokens(string Jwt, string OAuth)
{
    internal static async Task<IssuedTokens> CreateAsync(TenancyWebApp web, string code)
    {
        var jwt = await web.GetAsync(code + ".example.com", "/credentials/access").ConfigureAwait(false);
        var oauth = string.Empty;
        await TenancyWorkspace.InTenantAsync(web.Web.Services, code, services =>
        {
            oauth = services.GetRequiredService<AccessTokenIssuer>().Issue(new Grant("grant", "client", "7", [], "https://api.example.com", IsRefreshable: false), []);
            return Task.CompletedTask;
        }).ConfigureAwait(false);
        return new IssuedTokens(jwt, oauth);
    }
}
