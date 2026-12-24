using Larasharp.Framework.OAuth.Clients;
using Larasharp.Framework.OAuth.Tokens;

namespace Larasharp.Framework.OAuth.Endpoints;

internal static class TokenEndpoint
{
    internal static async Task HandleAsync(HttpContext context)
    {
        var services = context.RequestServices;
        var form = await OAuthParameters.ReadFormAsync(context).ConfigureAwait(false);
        var client = await services.GetRequiredService<ClientAuthenticator>()
            .AuthenticateAsync(context, form, context.RequestAborted).ConfigureAwait(false);
        var issued = await services.GetRequiredService<TokenGrants>()
            .IssueAsync(client, form, context.RequestAborted).ConfigureAwait(false);
        var lifetime = services.GetRequiredService<OAuthOptions>().AccessTokenLifetime;
        await OAuthResponse.WriteAsync(context, StatusCodes.Status200OK, json =>
        {
            json.WriteString("access_token", issued.AccessToken);
            json.WriteString("token_type", "Bearer");
            json.WriteNumber("expires_in", (long)lifetime.TotalSeconds);
            if (issued.RefreshToken is { } refreshToken)
                json.WriteString("refresh_token", refreshToken);
            json.WriteString("scope", ScopeList.Format(issued.Scopes));
        }).ConfigureAwait(false);
    }
}
