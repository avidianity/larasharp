using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Larasharp.Framework.Tenancy.Processes;
using Npgsql;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>The PostgreSQL login of a cell, which has the same name on each of its servers.</summary>
internal sealed class CellLogins(CellServers servers, TimeProvider time)
{
    private static readonly TimeSpan SessionLimit = TimeSpan.FromSeconds(30);

    /// <summary>Gets the name of the login that the operation <c>cell.create</c> with this id creates. No other operation has it.</summary>
    internal static string NameOf(string cell, Guid operation) => $"{cell.Replace('-', '_')}_{operation.ToString("N")[16..]}";

    internal static string NameOf(CellRow cell) => cell.DatabaseLogin ?? NameOf(cell.Name, cell.Id);

    /// <summary>Creates the login, or gives the existing one the password again.</summary>
    internal Task CreateAsync(OperationRun run, string? server, string login, string verifier, CancellationToken cancellationToken) =>
        ChangeAsync(run, server, login, "create", "create_login", ("verifier", verifier), cancellationToken);

    /// <summary>Lets the login connect again.</summary>
    internal Task OpenAsync(OperationRun run, string? server, string login, CancellationToken cancellationToken) =>
        ChangeAsync(run, server, login, "open", "set_login", ("can_login", true), cancellationToken);

    /// <summary>Blocks the login, and ends its sessions.</summary>
    internal Task BlockAsync(OperationRun run, string? server, string login, CancellationToken cancellationToken) =>
        servers.ForEachAsync(run.Session.Sql, server, async (sql, address) =>
        {
            await run.StepAsync($"block login '{login}' on {CellServers.Describe(address)}", cancellationToken).ConfigureAwait(false);
            await sql.ExecuteAsync("set_login", cancellationToken, ("login", login), ("can_login", false)).ConfigureAwait(false);
            var isEmpty = await Waiting.UntilAsync(
                async token => (await sql.ListAsync("end_sessions", static reader => reader.GetBoolean(0), token, ("login", login)).ConfigureAwait(false)).Count == 0,
                SessionLimit,
                time,
                cancellationToken).ConfigureAwait(false);
            if (!isEmpty)
                throw new TenancyException($"Login '{login}' is blocked on {CellServers.Describe(address)}, but some of its sessions did not end in {SessionLimit.TotalSeconds:0} seconds.");
        });

    /// <summary>Removes the login of a cell that never became active. What it created in the central database then belongs to the control login.</summary>
    internal async Task DropAsync(OperationRun run, string? server, string login, CancellationToken cancellationToken)
    {
        await BlockAsync(run, server, login, cancellationToken).ConfigureAwait(false);
        await servers.ForEachAsync(run.Session.Sql, server, async (sql, address) =>
        {
            await run.StepAsync($"remove login '{login}' from {CellServers.Describe(address)}", cancellationToken).ConfigureAwait(false);
            try
            {
                await sql.ExecuteAsync("drop_login", cancellationToken, ("login", login)).ConfigureAwait(false);
            }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.DependentObjectsStillExist)
            {
                throw new TenancyException(
                    $"Login '{login}' still has rights or objects in other databases of {CellServers.Describe(address)}. Remove these, and then continue this operation.", error);
            }
        }).ConfigureAwait(false);
    }

    private Task ChangeAsync(
        OperationRun run, string? server, string login, string verb, string script, (string Name, object? Value) value, CancellationToken cancellationToken) =>
        servers.ForEachAsync(run.Session.Sql, server, async (sql, address) =>
        {
            await run.StepAsync($"{verb} login '{login}' on {CellServers.Describe(address)}", cancellationToken).ConfigureAwait(false);
            await sql.ExecuteAsync(script, cancellationToken, ("login", login), value).ConfigureAwait(false);
        });
}
