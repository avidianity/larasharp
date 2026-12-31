using Larasharp.Framework.Database;
using Larasharp.Framework.OAuth.Clients;
using System.Data.Common;

namespace Larasharp.Framework.OAuth.Consent;

/// <summary>Stores pending requests. Each one belongs to one browser and to the first user who opens it.</summary>
internal sealed class PendingRequestStore(OAuthSql sql, TimeProvider time)
{
    /// <summary>Stores a request and returns its opaque ID.</summary>
    internal async Task<string> AddAsync(PendingRequest request, string browser, CancellationToken cancellationToken)
    {
        var id = OpaqueToken.Create();
        await sql.ExecuteAsync("insert_request", cancellationToken,
            ("id_hash", OpaqueToken.Hash(id)), ("browser_hash", OpaqueToken.Hash(browser)), ("client_id", request.ClientId),
            ("client_name", request.ClientName),
            ("redirect_uri", RedirectUri.EncodeStored(request.RedirectUri, request.RedirectUriSupplied)),
            ("scopes", ScopeList.Format(request.Scopes)),
            ("state", request.State), ("challenge", request.Challenge), ("resource", request.Resource),
            ("refreshable", request.IsRefreshable), ("expires_at", request.ExpiresAt)).ConfigureAwait(false);
        return id;
    }

    /// <summary>Opens a request for a user. The first user to open it keeps it.</summary>
    internal Task<PendingRequest?> ClaimAsync(string id, string browser, string userId, CancellationToken cancellationToken) =>
        FindAsync("claim_request", id, browser, userId, cancellationToken);

    /// <summary>Removes a request that this user opened before and returns it, so one decision is final.</summary>
    internal Task<PendingRequest?> TakeAsync(string id, string browser, string userId, CancellationToken cancellationToken) =>
        FindAsync("take_request", id, browser, userId, cancellationToken);

    private Task<PendingRequest?> FindAsync(string query, string id, string browser, string userId, CancellationToken cancellationToken) =>
        sql.FirstAsync(query, Read, cancellationToken,
            ("id_hash", OpaqueToken.Hash(id)), ("browser_hash", OpaqueToken.Hash(browser)), ("user_id", userId), ("now", time.GetUtcNow()));

    private static PendingRequest Read(DbDataReader reader)
    {
        var (redirectUri, redirectUriSupplied) = RedirectUri.DecodeStored(reader.Get<string>("redirect_uri"));
        return new(
            reader.Get<string>("client_id"),
            reader.Get<string>("client_name"),
            redirectUri,
            redirectUriSupplied,
            ScopeList.Parse(reader.Get<string>("scopes")),
            reader.GetOrNull<string>("state"),
            reader.Get<string>("challenge"),
            reader.Get<string>("resource"),
            reader.Get<bool>("refreshable"),
            reader.Get<DateTimeOffset>("expires_at"));
    }
}
