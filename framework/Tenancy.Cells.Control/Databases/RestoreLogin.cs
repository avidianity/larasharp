using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Databases.Moves;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>
/// A login that exists only while <c>pg_restore</c> runs. A restore runs code of the tenant, for example the functions of an index.
/// This code can go back from the login of the cell to the login of the session, so that one must not be the control login.
/// The temporary login can only become the login of the cell, which the code of the tenant has anyway.
/// </summary>
internal static class RestoreLogin
{
    private const int Iterations = 4096;
    private const int SaltLength = 16;
    private const int PasswordLength = 48;

    internal static string NameOf(Guid move) => $"larasharp_restore_{move:N}";

    /// <summary>Creates the login for the unfinished copy, and returns the connection that uses it.</summary>
    internal static async Task<DatabaseConnectionOptions> CreateAsync(ServerSession server, TenantDatabaseMove move, CancellationToken cancellationToken)
    {
        var password = RandomNumberGenerator.GetHexString(PasswordLength, lowercase: true);
        var (login, database) = (ServerSession.Quote(NameOf(move.Id)), ServerSession.Quote(move.WorkName));
        await server.ChangeAsync(async () =>
        {
            foreach (var statement in (string[])
            [
                $"create role {login} login password {ServerSession.Literal(WriteVerifier(password))}",
                // The control login can then end the sessions of the login.
                $"grant {login} to {ServerSession.Quote(server.Server.Login)} with inherit true",
                $"grant {ServerSession.Quote(move.Target.Login)} to {login} with inherit false, set true",
                $"grant connect on database {database} to {login}",
            ])
            {
                await server.ExecuteAsync(statement, cancellationToken).ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);
        return move.Target.Server with { Database = move.WorkName, Username = NameOf(move.Id), Password = new Secret(password) };
    }

    /// <summary>
    /// Stops the login, also when the code of the tenant gave it another password.
    /// Then it deletes what the login owns in the copy and takes its rights there. Nothing of that comes from the source.
    /// PostgreSQL refuses this when an object of another owner needs one of these objects.
    /// </summary>
    /// <param name="server">The server of the copy.</param>
    /// <param name="inside">The unfinished copy.</param>
    /// <param name="move">The move.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    internal static async Task ClearAsync(ServerSession server, ServerSession inside, Guid move, CancellationToken cancellationToken)
    {
        await StopAsync(server, NameOf(move), cancellationToken).ConfigureAwait(false);
        await inside.ExecuteAsync($"drop owned by {ServerSession.Quote(NameOf(move))} restrict", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stops and deletes the login, when it exists.</summary>
    internal static async Task DropAsync(ServerSession server, Guid move, CancellationToken cancellationToken)
    {
        var name = NameOf(move);
        if (await server.ListAsync("copy_missing_roles", cancellationToken, ("names", (string[])[name])).ConfigureAwait(false) is [_])
            return;
        await StopAsync(server, name, cancellationToken).ConfigureAwait(false);
        await server.ChangeAsync(async () =>
        {
            foreach (var database in await server.ListAsync("copy_connect_rights", cancellationToken, ("login", name)).ConfigureAwait(false))
                await server.ExecuteAsync($"revoke connect on database {ServerSession.Quote(database)} from {ServerSession.Quote(name)}", cancellationToken).ConfigureAwait(false);
            await server.ExecuteAsync($"drop role {ServerSession.Quote(name)}", cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    private static async Task StopAsync(ServerSession server, string name, CancellationToken cancellationToken)
    {
        await server.ExecuteAsync($"alter role {ServerSession.Quote(name)} nologin", cancellationToken).ConfigureAwait(false);
        await SessionEnd.EndLoginAsync(server, name, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes what PostgreSQL stores for a password (RFC 5803), so the password itself never comes into a log of the server.</summary>
    internal static string WriteVerifier(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, SHA256.HashSizeInBytes);
        var stored = SHA256.HashData(HMACSHA256.HashData(salted, "Client Key"u8));
        var server = HMACSHA256.HashData(salted, "Server Key"u8);
        return $"SCRAM-SHA-256${Iterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(stored)}:{Convert.ToBase64String(server)}";
    }
}
