using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;
using Larasharp.Framework.Tenancy.Processes;
using Npgsql;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>The PostgreSQL login of a cell, which has the same name on each of its servers.</summary>
internal sealed class CellLogins(ControlDatabase central, CellServers servers, TimeProvider time)
{
    private static readonly TimeSpan SessionLimit = TimeSpan.FromSeconds(30);

    /// <summary>Gets the name of the login that the operation <c>cell.create</c> with this id creates. No other operation has it.</summary>
    internal static string NameOf(string cell, Guid operation) => $"{cell.Replace('-', '_')}_{operation.ToString("N")[16..]}";

    internal static string NameOf(CellRow cell) => cell.DatabaseLogin ?? NameOf(cell.Name, cell.Id);

    /// <summary>Creates the login, or gives the existing one the password again.</summary>
    internal Task CreateAsync(OperationRun run, string? server, string login, string verifier, CancellationToken cancellationToken) =>
        servers.ForEachAsync(run.Session.Sql, server, (sql, address) =>
            ChangeAsync(run, sql, address, login, "create", "create_login", ("verifier", verifier), cancellationToken));

    /// <summary>
    /// Lets the login connect again, in the transaction of the caller. The central server comes last, because its change stays locked until the
    /// end of that transaction, and the other name could mean the same server.
    /// </summary>
    internal async Task OpenAsync(OperationRun run, string? server, string login, CancellationToken cancellationToken)
    {
        if (server is not null)
            await servers.UseAsync(server, sql => ChangeAsync(run, sql, server, login, "open", "set_login", ("can_login", true), cancellationToken)).ConfigureAwait(false);
        await ChangeAsync(run, run.Session.Sql, null, login, "open", "set_login", ("can_login", true), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Blocks the login, and ends its sessions.</summary>
    internal Task BlockAsync(OperationRun run, string? server, string login, CancellationToken cancellationToken) =>
        servers.ForEachAsync(run.Session.Sql, server, async (sql, address) =>
        {
            await run.StepAsync($"block login '{login}' on {CellServers.Describe(address)}", cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(sql, address, "set_login", login, cancellationToken, ("can_login", false)).ConfigureAwait(false);
            var isEmpty = await Waiting.UntilAsync(
                async token => (await sql.ListAsync("end_sessions", static reader => reader.GetBoolean(0), token, ("login", login)).ConfigureAwait(false)).Count == 0,
                SessionLimit,
                time,
                cancellationToken).ConfigureAwait(false);
            if (!isEmpty)
                throw new TenancyException($"Login '{login}' is blocked on {CellServers.Describe(address)}, but some of its sessions did not end in {SessionLimit.TotalSeconds:0} seconds.");
        });

    /// <summary>Finds everything that would stop the control login on one of the servers, and changes nothing.</summary>
    /// <exception cref="TenancyException">A server does not answer, or the control login may not change the login of the cell.</exception>
    internal async Task CheckAsync(string cell, string? server, string login, CancellationToken cancellationToken)
    {
        List<string> problems = [];
        try
        {
            await servers.ForEachAsync(central.Sql, server, async (sql, address) => problems.AddRange(
                (await ListAsync(sql, "find_login_problems", login, cancellationToken).ConfigureAwait(false)).Select(problem => $"{problem} (on {CellServers.Describe(address)})"))).ConfigureAwait(false);
        }
        catch (TenancyException error)
        {
            throw new TenancyException($"{error.Message} If {CellServers.Describe(server)} is gone for good, run 'cell:retire {cell} --server-gone'.", error);
        }

        if (problems.Count > 0)
            throw new TenancyException(string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// Removes the login of a cell that never became active, with everything that it created. The control login never takes an object over,
    /// because a function of the cell could then run with its rights.
    /// </summary>
    internal async Task DropAsync(OperationRun run, string? server, string login, CancellationToken cancellationToken)
    {
        await BlockAsync(run, server, login, cancellationToken).ConfigureAwait(false);
        await servers.ForEachAsync(run.Session.Sql, server, async (sql, address) =>
        {
            await run.StepAsync($"remove login '{login}' from {CellServers.Describe(address)}", cancellationToken).ConfigureAwait(false);
            var left = await EmptyAsync(sql, address, login, cancellationToken).ConfigureAwait(false);
            foreach (var database in await ListAsync(sql, "list_login_databases", login, cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await servers.UseDatabaseAsync(address, database, async own =>
                        left.AddRange(await EmptyAsync(own, address, login, cancellationToken).ConfigureAwait(false))).ConfigureAwait(false);
                }
                catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.InsufficientPrivilege
                    or PostgresErrorCodes.ObjectNotInPrerequisiteState or PostgresErrorCodes.InvalidAuthorizationSpecification)
                {
                    left.Add($"something in database '{database}', which the control login cannot open");
                }
            }

            if (left.Count > 0)
                throw new TenancyException($"Login '{login}' still has these on {CellServers.Describe(address)}: {string.Join(", ", left)}. Remove them as their owner or as an administrator, and try again.");
            await ExecuteAsync(sql, address, "drop_login", login, cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>Removes the objects and the rights of the login from one database, and returns what must stay because of others.</summary>
    private static async Task<List<string>> EmptyAsync(EmbeddedSql sql, string? address, string login, CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteAsync(sql, address, "drop_owned", login, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.DependentObjectsStillExist)
        {
            // Objects of others need these, so all of them are still there, and the list below names them.
        }

        return [.. (await ListAsync(sql, "list_login_objects", login, cancellationToken).ConfigureAwait(false)).Select(static name => CellText.Clean(name))];
    }

    private static Task<List<string>> ListAsync(EmbeddedSql sql, string script, string login, CancellationToken cancellationToken) =>
        sql.ListAsync(script, static reader => reader.GetString(0), cancellationToken, ("login", login));

    private static async Task ChangeAsync(
        OperationRun run, EmbeddedSql sql, string? address, string login, string verb, string script, (string Name, object? Value) value, CancellationToken cancellationToken)
    {
        await run.StepAsync($"{verb} login '{login}' on {CellServers.Describe(address)}", cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(sql, address, script, login, cancellationToken, value).ConfigureAwait(false);
    }

    /// <exception cref="TenancyException">Another session uses the login or one of its objects. The scripts wait only 5 seconds for it.</exception>
    private static async Task ExecuteAsync(
        EmbeddedSql sql, string? address, string script, string login, CancellationToken cancellationToken, params (string Name, object? Value)[] values)
    {
        try
        {
            await sql.ExecuteAsync(script, cancellationToken, [("login", login), .. values]).ConfigureAwait(false);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw new TenancyException(
                $"The control tool waited for login '{login}' or one of its objects on {CellServers.Describe(address)}, because another session uses it in an open transaction. End that transaction, and try again.", error);
        }
    }
}
