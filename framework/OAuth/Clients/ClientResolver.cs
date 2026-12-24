using Larasharp.Framework.OAuth.Exceptions;

namespace Larasharp.Framework.OAuth.Clients;

/// <summary>Finds the active client behind a client ID, whether it is stored or described by a metadata document.</summary>
internal sealed class ClientResolver(ClientStore store, ClientMetadataFetcher fetcher, OAuthOptions options)
{
    /// <summary>Finds a client for a new authorization and downloads its metadata document when needed.</summary>
    internal async Task<OAuthClient?> DescribeAsync(string id, string caller, CancellationToken cancellationToken)
    {
        var client = await FindAsync(id, cancellationToken).ConfigureAwait(false);
        return client is not null && ClientMetadataUrl.IsValid(id)
            ? await fetcher.FetchAsync(id, caller, cancellationToken).ConfigureAwait(false)
            : client;
    }

    /// <summary>Finds a client that already holds a grant. An unreachable metadata document does not stop it from refreshing.</summary>
    internal async Task<OAuthClient?> FindAsync(string id, CancellationToken cancellationToken)
    {
        if (await store.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } stored)
            return stored.RevokedAt is null ? stored : null;
        return options.ClientIdMetadataDocuments && ClientMetadataUrl.IsValid(id)
            && options.AllowClientHost?.Invoke(new Uri(id).Host) != false
                ? ClientMetadataDocument.Known(id)
                : null;
    }

    /// <summary>Resolves the scopes of a request, or fails when the client asks for more than it can have.</summary>
    internal IReadOnlyList<string> RequestedScopes(OAuthClient client, string? requested)
    {
        var allowed = AllowedScopes(client);
        if (string.IsNullOrWhiteSpace(requested))
            return [.. options.DefaultScopes.Intersect(allowed, StringComparer.Ordinal)];
        var scopes = ScopeList.Parse(requested);
        return Array.TrueForAll(scopes, scope => allowed.Contains(scope, StringComparer.Ordinal))
            ? scopes
            : throw OAuthException.InvalidScope("The request contains a scope that is unknown or not allowed for this client.");
    }

    /// <summary>Lists the registered scopes that the client can have today.</summary>
    internal IReadOnlyList<string> AllowedScopes(OAuthClient client) =>
        [.. (client.Scopes
            ?? (client.IsSelfRegistered ? options.SelfRegisteredScopes : null)
            ?? options.Scopes.Select(scope => scope.Name)).Where(options.HasScope)];
}
