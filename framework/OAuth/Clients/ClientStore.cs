using Larasharp.Framework.Database;
using Larasharp.Framework.OAuth.Contracts;
using Larasharp.Framework.Support;
using System.Data.Common;

namespace Larasharp.Framework.OAuth.Clients;

/// <summary>Stores clients in the application database.</summary>
internal sealed class ClientStore(OAuthSql sql, OAuthOptions options, TimeProvider time) : IOAuthClients
{
    public Task<CreatedOAuthClient> CreateAsync(NewOAuthClient client, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        Validate(client);
        return InsertAsync(client, isSelfRegistered: false, cancellationToken);
    }

    public Task<OAuthClient?> FindAsync(string id, CancellationToken cancellationToken = default) =>
        sql.FirstAsync("find_client", Read, cancellationToken, ("id", id));

    public async Task<IReadOnlyList<OAuthClient>> ListAsync(CancellationToken cancellationToken = default) =>
        await sql.ListAsync("list_clients", Read, cancellationToken).ConfigureAwait(false);

    public async Task<bool> RevokeAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!ClientMetadataUrl.IsValid(id) && await FindAsync(id, cancellationToken).ConfigureAwait(false) is null)
            return false;
        return await sql.TransactionAsync(async () =>
        {
            var now = time.GetUtcNow();
            await sql.ExecuteAsync("revoke_client", cancellationToken, ("id", id), ("now", now)).ConfigureAwait(false);
            await sql.ExecuteAsync("revoke_client_grants", cancellationToken, ("client_id", id), ("now", now)).ConfigureAwait(false);
            await sql.ExecuteAsync("delete_client_consents", cancellationToken, ("client_id", id)).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<CreatedOAuthClient> InsertAsync(NewOAuthClient draft, bool isSelfRegistered, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var secret = draft.IsConfidential ? OpaqueToken.Create() : null;
        var client = new OAuthClient(Ulid.New(now).ToString(), draft.Name.Trim())
        {
            SecretHash = secret is null ? null : OpaqueToken.Hash(secret),
            RedirectUris = draft.RedirectUris,
            GrantTypes = draft.GrantTypes,
            Scopes = draft.Scopes,
            IsFirstParty = draft.IsFirstParty,
            IsSelfRegistered = isSelfRegistered,
            CreatedAt = now,
        };
        await sql.ExecuteAsync("insert_client", cancellationToken,
            ("id", client.Id), ("name", client.Name), ("secret_hash", client.SecretHash),
            ("redirect_uris", ScopeList.Format(client.RedirectUris)), ("grant_types", ScopeList.Format(client.GrantTypes)),
            ("scopes", client.Scopes is null ? null : ScopeList.Format(client.Scopes)), ("first_party", client.IsFirstParty),
            ("is_dynamic", isSelfRegistered), ("created_at", now)).ConfigureAwait(false);
        return new CreatedOAuthClient(client, secret is null ? null : new Secret(secret));
    }

    private void Validate(NewOAuthClient client)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(client.Name, nameof(client));
        if (client.GrantTypes.Count == 0 || client.GrantTypes.FirstOrDefault(type => !OAuthGrantTypes.All.Contains(type)) is not null)
            throw new ArgumentException($"Use the grant types {string.Join(", ", OAuthGrantTypes.All)}.", nameof(client));
        if (client.RedirectUris.FirstOrDefault(uri => !RedirectUri.IsAllowed(uri, allowPrivateScheme: true)) is { } invalid)
            throw new ArgumentException($"'{invalid}' is not an allowed redirect URI. Use HTTPS, or HTTP on a loopback address.", nameof(client));
        if (client.GrantTypes.Contains(OAuthGrantTypes.AuthorizationCode) && client.RedirectUris.Count == 0)
            throw new ArgumentException("A client that signs users in needs a redirect URI.", nameof(client));
        if (client.GrantTypes.Contains(OAuthGrantTypes.ClientCredentials) && (!client.IsConfidential || client.Scopes is null))
            throw new ArgumentException("A client that acts for itself needs a secret and an explicit list of scopes.", nameof(client));
        if (client.Scopes?.FirstOrDefault(scope => !options.HasScope(scope)) is { } unknown)
            throw new ArgumentException($"OAuth scope '{unknown}' is not registered.", nameof(client));
    }

    private static OAuthClient Read(DbDataReader reader) => new(reader.Get<string>("id"), reader.Get<string>("name"))
    {
        SecretHash = reader.GetOrNull<string>("secret_hash"),
        RedirectUris = ScopeList.Parse(reader.Get<string>("redirect_uris")),
        GrantTypes = ScopeList.Parse(reader.Get<string>("grant_types")),
        Scopes = reader.GetOrNull<string>("scopes") is { } scopes ? ScopeList.Parse(scopes) : null,
        IsFirstParty = reader.Get<bool>("first_party"),
        IsSelfRegistered = reader.Get<bool>("is_dynamic"),
        CreatedAt = reader.Get<DateTimeOffset>("created_at"),
        RevokedAt = reader.GetNullable<DateTimeOffset>("revoked_at"),
    };
}
