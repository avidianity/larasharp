using Larasharp.Framework.OAuth.Exceptions;
using System.Text;

namespace Larasharp.Framework.OAuth.Clients;

/// <summary>Identifies the client that calls an endpoint with HTTP Basic, form credentials, or a public client ID.</summary>
internal sealed class ClientAuthenticator(ClientResolver clients)
{
    private const string BasicPrefix = "Basic ";

    internal async Task<OAuthClient> AuthenticateAsync(HttpContext context, OAuthParameters form, CancellationToken cancellationToken)
    {
        var (id, secret) = ReadCredentials(context, form);
        var client = await clients.FindAsync(id, cancellationToken).ConfigureAwait(false) ?? throw OAuthException.InvalidClient();
        var isAuthentic = client.SecretHash is { } hash
            ? secret is not null && OpaqueToken.Matches(secret, hash)
            : secret is null;
        return isAuthentic ? client : throw OAuthException.InvalidClient();
    }

    private static (string Id, string? Secret) ReadCredentials(HttpContext context, OAuthParameters form)
    {
        var header = context.Request.Headers.Authorization.ToString();
        var formId = form.Optional("client_id");
        var formSecret = form.Optional("client_secret");
        if (!header.StartsWith(BasicPrefix, StringComparison.OrdinalIgnoreCase))
            return (formId ?? throw OAuthException.InvalidClient("The client_id parameter is required."), formSecret);
        if (formSecret is not null)
            throw OAuthException.InvalidRequest("Use one client authentication method.");
        var (id, secret) = DecodeBasic(header[BasicPrefix.Length..].Trim());
        return formId is null || formId == id
            ? (id, secret)
            : throw OAuthException.InvalidRequest("The client_id parameter does not match the authenticated client.");
    }

    private static (string Id, string Secret) DecodeBasic(string value)
    {
        var buffer = new byte[value.Length];
        if (Convert.TryFromBase64String(value, buffer, out var written)
            && Encoding.UTF8.GetString(buffer, 0, written).Split(':', 2) is [{ Length: > 0 } id, { Length: > 0 } secret])
        {
            (id, secret) = (System.Net.WebUtility.UrlDecode(id), System.Net.WebUtility.UrlDecode(secret));
            if (PlainText.IsStorable(id) && PlainText.IsStorable(secret))
                return (id, secret);
        }

        throw OAuthException.InvalidClient();
    }
}
