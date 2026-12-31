using Larasharp.Framework.OAuth.Clients;
using Larasharp.Framework.OAuth.Exceptions;
using Larasharp.Framework.OAuth.Tokens;

namespace Larasharp.Framework.OAuth.Consent;

/// <summary>Lets the signed-in user read, approve, or deny the pending request of the current browser.</summary>
internal sealed class Approvals(
    PendingRequestStore requests, ConsentStore consents, GrantStore grants, ClientResolver clients, OAuthSql sql, OAuthOptions options,
    OAuthAddresses addresses)
{
    internal async Task<OpenedRequest> OpenAsync(string id, string browser, string userId, CancellationToken cancellationToken)
    {
        var request = await requests.ClaimAsync(id, browser, userId, cancellationToken).ConfigureAwait(false)
            ?? throw OAuthException.RequestNotFound();
        var client = await clients.FindAsync(request.ClientId, cancellationToken).ConfigureAwait(false)
            ?? throw OAuthException.RequestNotFound();
        var resolved = request with { RedirectUri = ResolveRedirectUri(request, client) };
        return new OpenedRequest(
            resolved,
            client.IsSelfRegistered,
            await RequiresConsentAsync(client, resolved, userId, cancellationToken).ConfigureAwait(false),
            BrowserBinding.ApprovalToken(browser, id, userId));
    }

    /// <summary>Records the consent, creates the code, and returns the client URL that receives it.</summary>
    internal Task<string> ApproveAsync(string id, string browser, string userId, CancellationToken cancellationToken) =>
        sql.TransactionAsync(async () =>
        {
            var request = await TakeAsync(id, browser, userId, cancellationToken).ConfigureAwait(false);
            var client = await clients.FindAsync(request.ClientId, cancellationToken).ConfigureAwait(false) ?? throw OAuthException.RequestNotFound();
            var redirectUri = ResolveRedirectUri(request, client);
            await consents.RememberAsync(userId, request, cancellationToken).ConfigureAwait(false);
            var grant = await grants.CreateAsync(
                request.ClientId, userId, request.Scopes, request.Resource, request.IsRefreshable, options.CodeLifetime,
                cancellationToken).ConfigureAwait(false);
            var code = await grants.AddCodeAsync(
                grant.Id, request.RedirectUri, request.Challenge, options.CodeLifetime, cancellationToken).ConfigureAwait(false);
            return WebAddress.AddQuery(redirectUri, ("code", code), ("state", request.State), ("iss", addresses.Issuer));
        }, cancellationToken);

    internal async Task<string> DenyAsync(string id, string browser, string userId, CancellationToken cancellationToken)
    {
        var request = await TakeAsync(id, browser, userId, cancellationToken).ConfigureAwait(false);
        var redirectUri = request.RedirectUri.Length > 0
            ? request.RedirectUri
            : ResolveRedirectUri(request, await clients.FindAsync(request.ClientId, cancellationToken).ConfigureAwait(false) ?? throw OAuthException.RequestNotFound());
        return WebAddress.AddQuery(redirectUri,
            ("error", "access_denied"), ("error_description", "The user denied the request."), ("state", request.State), ("iss", addresses.Issuer));
    }

    private static string ResolveRedirectUri(PendingRequest request, OAuthClient client) =>
        request.RedirectUri.Length > 0
            ? request.RedirectUri
            : client.RedirectUris is [var only] ? only : throw OAuthException.RequestNotFound();

    private async Task<PendingRequest> TakeAsync(string id, string browser, string userId, CancellationToken cancellationToken) =>
        await requests.TakeAsync(id, browser, userId, cancellationToken).ConfigureAwait(false) ?? throw OAuthException.RequestNotFound();

    /// <summary>Always asks when any program on the device could receive the redirect and claim to be the client.</summary>
    private async Task<bool> RequiresConsentAsync(OAuthClient client, PendingRequest request, string userId, CancellationToken cancellationToken)
    {
        if (!request.RedirectUri.StartsWith("https://", StringComparison.Ordinal))
            return true;
        return !client.IsFirstParty && !await consents.CoversAsync(userId, request, cancellationToken).ConfigureAwait(false);
    }
}
