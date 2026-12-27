using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>
/// Keeps revoked tokens in the database of the current work, so they stay revoked in every cell.
/// The tokens of a tenant are in its own database, which moves with it. All other tokens are in the central database.
/// </summary>
/// <param name="services">The service scope of the current work.</param>
/// <param name="manager">Opens the central database.</param>
/// <param name="tenancy">The current tenant.</param>
/// <param name="time">The clock.</param>
internal sealed class DatabaseTokenRevocationStore(IServiceProvider services, IDatabaseManager manager, ITenancy tenancy, TimeProvider time)
    : ITokenRevocationStore
{
    /// <summary>Each token names this place, so a token that was revoked in the cache of an older installation cannot become valid here.</summary>
    internal static readonly JwtRevocationPlace Place = new("database");

    /// <summary>Another machine can be behind the clock of this one, and still accepts a token that has ended here.</summary>
    private static readonly TimeSpan ExpiredRowLifetime = TimeSpan.FromDays(1);
    private const string UndefinedTable = "42P01";
    private const string InvalidSchemaName = "3F000";

    private EmbeddedSql Sql => CellsSql.On(
        (tenancy.Current is null ? manager.CentralConnection() : services.GetRequiredService<IDatabaseConnection>()).OnWrite());

    public Task RevokeAsync(string tokenId, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenId);
        return lifetime <= TimeSpan.Zero ? Task.CompletedTask : WriteAsync("revoke_token", tokenId, lifetime, cancellationToken);
    }

    public async Task<bool> TryRevokeAsync(string tokenId, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenId);
        return ttl > TimeSpan.Zero && await WriteAsync("try_revoke_token", tokenId, ttl, cancellationToken).ConfigureAwait(false) > 0;
    }

    public async Task<bool> IsRevokedAsync(string tokenId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenId);
        var found = await NamedAsync(Sql.ListAsync(
            "is_token_revoked", static reader => reader.GetString(0), cancellationToken, ("token_id", tokenId), ("now", time.GetUtcNow()))).ConfigureAwait(false);
        return found.Count > 0;
    }

    private async Task<int> WriteAsync(string statement, string tokenId, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var expiresAt = lifetime < DateTimeOffset.MaxValue - now ? now + lifetime : DateTimeOffset.MaxValue;
        (string, object?)[] parameters = statement == "revoke_token"
            ? [("token_id", tokenId), ("expires_at", expiresAt)]
            : [("token_id", tokenId), ("expires_at", expiresAt), ("now", now)];
        var written = await NamedAsync(Sql.ExecuteAsync(statement, cancellationToken, parameters)).ConfigureAwait(false);
        await Sql.ExecuteAsync("delete_expired_tokens", cancellationToken, ("expired_before", now - ExpiredRowLifetime)).ConfigureAwait(false);
        return written;
    }

    private async Task<T> NamedAsync<T>(Task<T> work)
    {
        try
        {
            return await work.ConfigureAwait(false);
        }
        catch (DbException error) when (error.SqlState is UndefinedTable or InvalidSchemaName)
        {
            throw new TenancyException(
                tenancy.Current is { } tenant
                    ? $"The database of tenant '{tenant.Code}' has no table for revoked tokens. Run 'cell:install' and then 'tenant:migrate'."
                    : "The central database has no table for revoked tokens. Run 'cell:install' and then 'migrate'.",
                error);
        }
    }
}
