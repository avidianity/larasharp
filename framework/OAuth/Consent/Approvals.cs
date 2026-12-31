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
        return new OpenedRequest(
            request,
            client.IsSelfRegistered,
            await RequiresConsentAsync(client, request, userId, cancellationToken).ConfigureAwait(false),
            BrowserBinding.ApprovalToken(browser, id, userId));
    }

    /// <summary>Records the consent, creates the code, and returns the client URL that receives it.</summary>
    internal Task<string> ApproveAsync(string id, string browser, string userId, CancellationToken cancellationToken) =>
        sql.TransactionAsync(async () =>
        {
            var request = await TakeAsync(id, browser, userId, cancellationToken).ConfigureAwait(false);
            if (await clients.FindAsync(request.ClientId, cancellationToken).ConfigureAwait(false) is null)
                throw OAuthException.RequestNotFound();
            await consents.RememberAsync(userId, request, cancellationToken).ConfigureAwait(false);
            var grant = await grants.CreateAsync(
                request.ClientId, userId, request.Scopes, request.Resource, request.IsRefreshable, options.CodeLifetime,
                cancellationToken).ConfigureAwait(false);
            var code = await grants.AddCodeAsync(
                grant.Id, request.RedirectUri, request.RedirectUriSupplied, request.Challenge, options.CodeLifetime, cancellationToken).ConfigureAwait(false);
            return WebAddress.AddQuery(request.RedirectUri, ("code", code), ("state", request.State), ("iss", addresses.Issuer));
        }, cancellationToken);

    internal async Task<string> DenyAsync(string id, string browser, string userId, CancellationToken cancellationToken)
    {
        var request = await TakeAsync(id, browser, userId, cancellationToken).ConfigureAwait(false);
        return WebAddress.AddQuery(request.RedirectUri,
            ("error", "access_denied"), ("error_description", "The user denied the request."), ("state", request.State), ("iss", addresses.Issuer));
    }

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
