using Larasharp.Framework.OAuth.Clients;

namespace Larasharp.Framework.OAuth.Endpoints;

internal static class RegistrationEndpoint
{
    internal static async Task HandleAsync(HttpContext context)
    {
        using var body = await OAuthRequestBody.ReadJsonAsync(context).ConfigureAwait(false);
        var (created, method) = await context.RequestServices.GetRequiredService<ClientRegistration>()
            .RegisterAsync(body.RootElement, context.RequestAborted).ConfigureAwait(false);
        var client = created.Client;
        await OAuthResponse.WriteAsync(context, StatusCodes.Status201Created, json =>
        {
            json.WriteString("client_id", client.Id);
            json.WriteNumber("client_id_issued_at", client.CreatedAt.ToUnixTimeSeconds());
            if (created.Secret is { } secret)
            {
                json.WriteString("client_secret", secret.Reveal());
                json.WriteNumber("client_secret_expires_at", 0);
            }

            json.WriteString("client_name", client.Name);
            json.WriteStrings("redirect_uris", client.RedirectUris);
            json.WriteStrings("grant_types", client.GrantTypes);
            json.WriteStrings("response_types", ["code"]);
            json.WriteString("token_endpoint_auth_method", method);
            json.WriteString("scope", ScopeList.Format(client.Scopes ?? []));
        }).ConfigureAwait(false);
    }
}
