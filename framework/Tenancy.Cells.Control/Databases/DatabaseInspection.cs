using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Finds before the first change what would stop a copy, or what a copy would lose.</summary>
internal static class DatabaseInspection
{
    private const int Shown = 10;

    /// <summary>A reason can hold a statement for the operator, which must stay complete.</summary>
    private const int ReasonLength = 1000;

    internal static async Task<DatabaseCopyReport> RunAsync(MoveServers servers, DatabaseTools tools, CancellationToken cancellationToken)
    {
        var (move, source, target) = (servers.Move, servers.Source, servers.Target);
        TenantDatabaseName.Validate(move.Target.Name);
        var state = await DatabaseState.GetAsync(source, move.Source, cancellationToken).ConfigureAwait(false);
        DatabaseFence.RequireFree(state, move);
        if (await source.ListAsync("copy_prepared", cancellationToken, ("name", move.Source.Name)).ConfigureAwait(false) is [var prepared, ..])
            throw new TenancyException($"Database '{move.Source.Name}' has the prepared transaction '{CellText.Clean(prepared)}'. Commit it or roll it back first.");
        await CheckLoginsAsync(servers, cancellationToken).ConfigureAwait(false);
        if (!target.Server.CanCreateDatabases)
            throw new TenancyException($"The control login may not create a database on '{move.Target.Address}'. Run as an administrator: alter role <control login> createdb;");
        if (servers.IsBetweenServers && !target.Server.CanCreateLogins)
            throw new TenancyException($"The control login may not create a login on '{move.Target.Address}', and a restore needs one. Run as an administrator: alter role <control login> createrole;");
        if (await DatabaseState.FindAsync(target, move.Target.Name, move.Target.Login, cancellationToken).ConfigureAwait(false) is not null)
            throw new TenancyException($"There is already a database '{move.Target.Name}' on the server '{move.Target.Address}', and it is not an unused copy of this move.");
        return await DatabaseWindow.UseAsync(
            source, move.Source, move.Id, inside => ReadAsync(servers, tools, state, inside, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private static async Task CheckLoginsAsync(MoveServers servers, CancellationToken cancellationToken)
    {
        var (from, to) = (servers.Move.Source.Login, servers.Move.Target.Login);
        var ownsMore = await DatabaseLogin.RequireAsync(servers.Source, from, cancellationToken).ConfigureAwait(false);
        await DatabaseLogin.RequireAsync(servers.Target, to, cancellationToken).ConfigureAwait(false);
        if (servers.IsBetweenServers)
            return;
        if (from == to)
            throw new TenancyException($"Both cells use the login '{from}' on one server. Give each cell its own login.");
        if (ownsMore)
            throw new TenancyException($"The login '{from}' owns a database or a tablespace, which would go to the login '{to}'. Give it another owner first.");
    }

    private static async Task<DatabaseCopyReport> ReadAsync(
        MoveServers servers, DatabaseTools tools, DatabaseState state, ServerSession inside, CancellationToken cancellationToken)
    {
        var move = servers.Move;
        var reasons = await DatabaseRefusals.ListAsync(inside, move.Source, servers.IsBetweenServers, cancellationToken).ConfigureAwait(false);
        var facts = (await inside.Sql.ListAsync("copy_facts", DatabaseFacts.Read, cancellationToken).ConfigureAwait(false)).Single();
        if (facts.MadeWithSortVersion != facts.SortVersion)
        {
            reasons.Add(
                $"the sort order '{facts.Locale}' has another version than when the database was made, so indexes can be wrong; " +
                $"run: reindex database {ServerSession.Quote(move.Source.Name)}; and then: alter database {ServerSession.Quote(move.Source.Name)} refresh collation version;");
        }

        var settings = await DatabaseSetting.ListAsync(servers.Source, move.Source, cancellationToken).ConfigureAwait(false);
        foreach (var name in await servers.Target.ListAsync(
            "copy_forbidden_settings", cancellationToken, ("names", settings.Select(static setting => setting.Name).ToArray())).ConfigureAwait(false))
        {
            reasons.Add($"the control login may not write the setting \"{name}\" of the database; reset it");
        }

        reasons.AddRange(await FindRoleReasonsAsync(servers, inside, cancellationToken).ConfigureAwait(false));
        var warnings = servers.IsBetweenServers
            ? await ServerInspection.RunAsync(servers, tools, state, facts, inside, reasons, cancellationToken).ConfigureAwait(false)
            : [];
        return reasons.Count == 0
            ? new DatabaseCopyReport(facts.Size, servers.IsBetweenServers, [.. warnings.Select(static warning => CellText.Clean(warning, ReasonLength))])
            : throw new TenancyException(
                $"Database '{move.Source.Name}' cannot move:{Environment.NewLine}- " +
                string.Join($"{Environment.NewLine}- ", reasons.Take(Shown).Select(static reason => CellText.Clean(reason, ReasonLength))) +
                (reasons.Count > Shown ? $"{Environment.NewLine}and {reasons.Count - Shown} more reasons" : ""));
    }

    private static async Task<List<string>> FindRoleReasonsAsync(MoveServers servers, ServerSession inside, CancellationToken cancellationToken)
    {
        var move = servers.Move;
        var grants = await DatabaseGrant.ListAsync(inside, move.Source.Login, cancellationToken).ConfigureAwait(false);
        var policies = await inside.Sql.ListAsync("copy_policy_roles", static reader => reader.GetString(3), cancellationToken).ConfigureAwait(false);
        string[] names = [.. grants.Select(static grant => grant.Role).OfType<string>().Concat(policies).Distinct(StringComparer.Ordinal)];
        var missing = await servers.Target.ListAsync("copy_missing_roles", cancellationToken, ("names", names)).ConfigureAwait(false);
        List<string> reasons = [.. missing.Select(static name => $"the role \"{name}\" has rights, but it does not exist on the other server; create it there")];
        if (names.Contains(move.Target.Login, StringComparer.Ordinal))
            reasons.Add($"the login \"{move.Target.Login}\" of the new cell has rights in it already; revoke them");
        return reasons;
    }
}
