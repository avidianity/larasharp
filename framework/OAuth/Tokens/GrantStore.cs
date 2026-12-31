using Larasharp.Framework.Database;
using Larasharp.Framework.OAuth.Clients;
using Larasharp.Framework.Support;
using System.Data.Common;

namespace Larasharp.Framework.OAuth.Tokens;

/// <summary>Stores grants with their codes and refresh tokens. Each credential is consumed by one atomic update.</summary>
internal sealed class GrantStore(OAuthSql sql, TimeProvider time)
{
    private static readonly TimeSpan UsePrecision = TimeSpan.FromHours(1);

    internal async Task<Grant> CreateAsync(
        string clientId, string? userId, IReadOnlyList<string> scopes, string resource, bool isRefreshable, TimeSpan lifetime,
        CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var grant = new Grant(Ulid.New(now).ToString(), clientId, userId, scopes, resource, isRefreshable);
        await sql.ExecuteAsync("insert_grant", cancellationToken,
            ("id", grant.Id), ("client_id", clientId), ("user_id", userId), ("scopes", ScopeList.Format(scopes)),
            ("resource", resource), ("refreshable", isRefreshable), ("created_at", now), ("expires_at", now + lifetime)).ConfigureAwait(false);
        await TouchClientAsync(clientId, cancellationToken).ConfigureAwait(false);
        return grant;
    }

    /// <summary>Returns a grant only while neither it nor its client is revoked.</summary>
    internal Task<Grant?> FindActiveAsync(string id, CancellationToken cancellationToken) =>
        sql.FirstAsync("find_active_grant", ReadGrant, cancellationToken, ("id", id));

    internal async Task ExtendAsync(Grant grant, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        await sql.ExecuteAsync("extend_grant", cancellationToken, ("id", grant.Id), ("expires_at", time.GetUtcNow() + lifetime)).ConfigureAwait(false);
        await TouchClientAsync(grant.ClientId, cancellationToken).ConfigureAwait(false);
    }

    internal Task RevokeAsync(string id, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("revoke_grant", cancellationToken, ("id", id), ("now", time.GetUtcNow()));

    internal async Task<string> AddCodeAsync(
        string grantId, string redirectUri, bool redirectUriSupplied, string challenge, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        var code = OpaqueToken.Create();
        await sql.ExecuteAsync("insert_code", cancellationToken,
            ("hash", OpaqueToken.Hash(code)), ("grant_id", grantId),
            ("redirect_uri", RedirectUri.EncodeStored(redirectUri, redirectUriSupplied)),
            ("challenge", challenge), ("expires_at", time.GetUtcNow() + lifetime)).ConfigureAwait(false);
        return code;
    }

    /// <summary>Consumes an unused code of the client. A second use returns null and revokes the grant.</summary>
    internal Task<AuthorizationCode?> TakeCodeAsync(string code, string clientId, CancellationToken cancellationToken) =>
        TakeAsync("take_code", "revoke_replayed_code", code, clientId, ReadCode, cancellationToken);

    internal async Task<string> AddRefreshTokenAsync(string grantId, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        var token = OpaqueToken.Create();
        await sql.ExecuteAsync("insert_refresh_token", cancellationToken,
            ("hash", OpaqueToken.Hash(token)), ("grant_id", grantId), ("expires_at", time.GetUtcNow() + lifetime)).ConfigureAwait(false);
        return token;
    }

    /// <summary>Consumes an unused refresh token of the client. A second use returns null and revokes the grant.</summary>
    internal Task<RefreshToken?> TakeRefreshTokenAsync(string token, string clientId, CancellationToken cancellationToken) =>
        TakeAsync("take_refresh_token", "revoke_replayed_refresh_token", token, clientId, ReadRefreshToken, cancellationToken);

    internal Task<RefreshToken?> FindRefreshTokenAsync(string token, CancellationToken cancellationToken) =>
        sql.FirstAsync("find_refresh_token", ReadRefreshToken, cancellationToken, ("hash", OpaqueToken.Hash(token)));

    /// <summary>Deletes expired rows and dynamic clients that nobody uses.</summary>
    internal Task<int> PurgeAsync(TimeSpan retention, TimeSpan unusedClientAge, CancellationToken cancellationToken) =>
        sql.TransactionAsync(() => sql.ExecuteAsync("purge", cancellationToken,
            ("expired_before", time.GetUtcNow() - retention), ("used_before", time.GetUtcNow() - unusedClientAge)), cancellationToken);

    /// <summary>Records the last use of a self-registered client. Frequent use writes once an hour, so requests do not wait for one row.</summary>
    private Task<int> TouchClientAsync(string clientId, CancellationToken cancellationToken) =>
        sql.ExecuteAsync("touch_client", cancellationToken,
            ("id", clientId), ("now", time.GetUtcNow()), ("stale_before", time.GetUtcNow() - UsePrecision));

    private async Task<T?> TakeAsync<T>(
        string take, string revoke, string credential, string clientId, Func<DbDataReader, T> map, CancellationToken cancellationToken)
        where T : class
    {
        (string, object?)[] parameters = [("hash", OpaqueToken.Hash(credential)), ("client_id", clientId), ("now", time.GetUtcNow())];
        if (await sql.FirstAsync(take, map, cancellationToken, parameters).ConfigureAwait(false) is { } row)
            return row;
        await sql.ExecuteAsync(revoke, cancellationToken, parameters).ConfigureAwait(false);
        return null;
    }

    private static Grant ReadGrant(DbDataReader reader) => new(
        reader.Get<string>("id"),
        reader.Get<string>("client_id"),
        reader.GetOrNull<string>("user_id"),
        ScopeList.Parse(reader.Get<string>("scopes")),
        reader.Get<string>("resource"),
        reader.Get<bool>("refreshable"));

    private static AuthorizationCode ReadCode(DbDataReader reader)
    {
        var (redirectUri, redirectUriSupplied) = RedirectUri.DecodeStored(reader.Get<string>("redirect_uri"));
        return new(
            reader.Get<string>("grant_id"),
            redirectUri,
            redirectUriSupplied,
            reader.Get<string>("challenge"),
            reader.Get<DateTimeOffset>("expires_at"));
    }

    private static RefreshToken ReadRefreshToken(DbDataReader reader) => new(
        reader.Get<string>("grant_id"),
        reader.Get<DateTimeOffset>("expires_at"),
        reader.Get<bool>("is_used"));
}
