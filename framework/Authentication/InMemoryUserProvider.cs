using System.Collections.Concurrent;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Authentication;

/// <summary>Thread-safe in-memory user provider for tests and prototypes.</summary>
public sealed class InMemoryUserProvider : IAuthUserProvider, ISingleServerOnly
{
    private readonly ConcurrentDictionary<string, IAuthenticatable> users = new(StringComparer.Ordinal);

    public string SingleServerReason => "InMemoryUserProvider stores users only in process memory.";
    public string SingleServerFix => "Register a database-backed or shared IAuthUserProvider.";

    public InMemoryUserProvider Add(IAuthenticatable user)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(user.AuthIdentifier);
        users[user.AuthIdentifier] = user;
        return this;
    }

    public Task<IAuthenticatable?> FindByIdAsync(string identifier, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(users.TryGetValue(identifier, out var user) ? user : null);
    }

    public Task<IAuthenticatable?> FindByCredentialsAsync(
        IReadOnlyDictionary<string, string> credentials,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        cancellationToken.ThrowIfCancellationRequested();

        var lookups = credentials
            .Where(pair => !string.Equals(pair.Key, "password", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (lookups.Length == 0)
            return Task.FromResult<IAuthenticatable?>(null);

        foreach (var candidate in users.Values)
        {
            if (lookups.All(entry => MatchesEntry(candidate, entry.Key, entry.Value)))
                return Task.FromResult<IAuthenticatable?>(candidate);
        }

        return Task.FromResult<IAuthenticatable?>(null);
    }

    private static bool MatchesEntry(IAuthenticatable candidate, string key, string expected)
    {
        if (IsIdentifierKey(key))
            return string.Equals(candidate.AuthIdentifier, expected, StringComparison.Ordinal);

        if (candidate.AuthClaims is not null && TryGetClaim(candidate.AuthClaims, key, out var actual))
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);

        return IsFallbackIdentifierKey(key)
            && string.Equals(candidate.AuthIdentifier, expected, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsIdentifierKey(string key) =>
        key.Equals("id", StringComparison.OrdinalIgnoreCase)
        || key.Equals("identifier", StringComparison.OrdinalIgnoreCase)
        || key.Equals("sub", StringComparison.OrdinalIgnoreCase);

    private static bool IsFallbackIdentifierKey(string key) =>
        key.Equals("email", StringComparison.OrdinalIgnoreCase)
        || key.Equals("username", StringComparison.OrdinalIgnoreCase);

    private static bool TryGetClaim(IReadOnlyDictionary<string, string> claims, string key, out string value)
    {
        if (claims.TryGetValue(key, out value!))
            return true;

        foreach (var pair in claims)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        value = string.Empty;
        return false;
    }
}
