using Larasharp.Framework.Tenancy.Databases.Moves;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>Makes the copy under its work name, and gives it the final name in the same transaction that completes it.</summary>
internal sealed class DatabaseCopier(DatabaseTools tools)
{
    internal async Task CopyAsync(MoveServers servers, CancellationToken cancellationToken)
    {
        var move = servers.Move;
        var state = await DatabaseFence.RequireAsync(servers.Source, move.Source, move.Id, cancellationToken).ConfigureAwait(false);
        DumpFolder.Delete(tools.DumpRoot, move.Id);
        var made = await DatabaseState.FindAsync(servers.Target, move.Target.Name, move.Target.Login, cancellationToken).ConfigureAwait(false);
        if (made is not null && DatabaseMark.IsCopy(made.Mark.Current, move.Id))
        {
            await DatabaseFence.CloseAsync(servers.Source, move.Source, move.Id, cancellationToken).ConfigureAwait(false);
            return;
        }

        await DatabaseDrop.DropWorkAsync(servers.Target, move, cancellationToken).ConfigureAwait(false);
        await DatabaseInspection.RunAsync(servers, tools, cancellationToken).ConfigureAwait(false);
        var settings = await DatabaseSetting.ListAsync(servers.Source, move.Source, cancellationToken).ConfigureAwait(false);
        if (servers.IsBetweenServers)
            await CopyBetweenServersAsync(servers, state, cancellationToken).ConfigureAwait(false);
        else
            await CopyOnServerAsync(servers, cancellationToken).ConfigureAwait(false);
        await FinishAsync(servers, state, settings, cancellationToken).ConfigureAwait(false);
    }

    private static async Task CopyOnServerAsync(MoveServers servers, CancellationToken cancellationToken)
    {
        var (move, server) = (servers.Move, servers.Target);
        var (grants, schemas) = await ReadRightsAsync(servers, cancellationToken).ConfigureAwait(false);
        await DatabaseFence.CloseAsync(server, move.Source, move.Id, cancellationToken).ConfigureAwait(false);
        await server.ExecuteAsync(
            $"create database {ServerSession.Quote(move.WorkName)} template {ServerSession.Quote(move.Source.Name)} allow_connections false",
            cancellationToken).ConfigureAwait(false);
        await OpenWorkAsync(server, move, forRestore: false, cancellationToken).ConfigureAwait(false);
        await UseWorkAsync(move, inside => inside.ChangeAsync(async () =>
        {
            var (from, to) = (ServerSession.Quote(move.Source.Login), ServerSession.Quote(move.Target.Login));
            foreach (var schema in schemas)
                await inside.ExecuteAsync($"alter schema {ServerSession.Quote(schema)} owner to {to}", cancellationToken).ConfigureAwait(false);
            foreach (var schema in await inside.ListAsync("copy_schema_owners", cancellationToken, ("login", "pg_database_owner")).ConfigureAwait(false))
                await inside.ExecuteAsync($"grant create on schema {ServerSession.Quote(schema)} to {to}", cancellationToken).ConfigureAwait(false);
            await DatabaseGrant.ClearDefaultsAsync(inside, move.Target with { Login = move.Source.Login }, cancellationToken).ConfigureAwait(false);
            await inside.ExecuteAsync($"reassign owned by {from} to {to}", cancellationToken).ConfigureAwait(false);
            await DatabaseGrant.ApplyAsync(inside, grants, move.Target, cancellationToken).ConfigureAwait(false);
        }, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private async Task CopyBetweenServersAsync(MoveServers servers, DatabaseState state, CancellationToken cancellationToken)
    {
        var (move, target) = (servers.Move, servers.Target);
        var (grants, schemas) = await ReadRightsAsync(servers, cancellationToken).ConfigureAwait(false);
        using var folder = DumpFolder.Create(tools.DumpRoot, move.Id);
        await DatabaseWindow.OpenAsync(
            servers.Source, move.Source, () => tools.DumpAsync(move.Source, move.Id, folder.Files, cancellationToken), cancellationToken).ConfigureAwait(false);
        await DatabaseFence.CloseAsync(servers.Source, move.Source, move.Id, cancellationToken).ConfigureAwait(false);
        await target.ExecuteAsync(
            $"create database {ServerSession.Quote(move.WorkName)} template template0 allow_connections false {DatabaseLocale.Write(state.Locale)}",
            cancellationToken).ConfigureAwait(false);
        await OpenWorkAsync(target, move, forRestore: true, cancellationToken).ConfigureAwait(false);
        var login = ServerSession.Quote(move.Target.Login);
        var publicRight = schemas.Contains("public", StringComparer.Ordinal) ? $"alter schema public owner to {login}" : $"grant create on schema public to {login}";
        await UseWorkAsync(move, inside => inside.ExecuteAsync(publicRight, cancellationToken), cancellationToken).ConfigureAwait(false);
        var restore = await RestoreLogin.CreateAsync(target, move, cancellationToken).ConfigureAwait(false);
        await tools.RestoreAsync(move.Target with { Server = restore }, move.Id, folder.Files, cancellationToken).ConfigureAwait(false);
        await UseWorkAsync(move, inside => RestoreLogin.ClearAsync(target, inside, move.Id, cancellationToken), cancellationToken).ConfigureAwait(false);
        await RestoreLogin.DropAsync(target, move.Id, cancellationToken).ConfigureAwait(false);
        await UseWorkAsync(move, async inside =>
        {
            await DatabaseGrant.ApplyAsync(inside, grants, move.Target, cancellationToken).ConfigureAwait(false);
            await inside.ExecuteAsync("analyze", cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the rights in the source, and the schemas that the login of its cell owns.</summary>
    private static Task<(List<DatabaseGrant> Grants, List<string> Schemas)> ReadRightsAsync(MoveServers servers, CancellationToken cancellationToken)
    {
        var (source, login) = (servers.Move.Source, servers.Move.Source.Login);
        return DatabaseWindow.UseAsync(servers.Source, source, servers.Move.Id, async inside =>
        {
            var grants = await DatabaseGrant.ListAsync(inside, login, cancellationToken).ConfigureAwait(false);
            return (grants, await inside.ListAsync("copy_schema_owners", cancellationToken, ("login", login)).ConfigureAwait(false));
        }, cancellationToken);
    }

    /// <summary>Lets only the control login into the new database, and the login of the cell for a restore.</summary>
    private static Task OpenWorkAsync(ServerSession server, TenantDatabaseMove move, bool forRestore, CancellationToken cancellationToken) => server.ChangeAsync(async () =>
    {
        var name = ServerSession.Quote(move.WorkName);
        await server.ExecuteAsync($"revoke all on database {name} from public", cancellationToken).ConfigureAwait(false);
        if (forRestore)
            await server.ExecuteAsync($"grant create on database {name} to {ServerSession.Quote(move.Target.Login)}", cancellationToken).ConfigureAwait(false);
        await DatabaseFence.AllowAsync(server, move.WorkName, allow: true, cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    private static async Task UseWorkAsync(TenantDatabaseMove move, Func<ServerSession, Task> work, CancellationToken cancellationToken)
    {
        var inside = await ServerSession.OpenAsync(WorkOf(move).Server, move.Id, cancellationToken).ConfigureAwait(false);
        await using var lifetime = inside.ConfigureAwait(false);
        await work(inside).ConfigureAwait(false);
    }

    private static TenantDatabase WorkOf(TenantDatabaseMove move) => move.Target with { Server = move.Target.Server with { Database = move.WorkName } };

    /// <summary>Completes the copy. The login of the cell gets no right on it yet, and the comment says which ones it needs.</summary>
    private static async Task FinishAsync(
        MoveServers servers, DatabaseState source, List<DatabaseSetting> settings, CancellationToken cancellationToken)
    {
        var (move, server) = (servers.Move, servers.Target);
        var (name, login) = (ServerSession.Quote(move.WorkName), ServerSession.Quote(move.Target.Login));
        await SessionEnd.ClearAsync(server, move.WorkName, cancellationToken).ConfigureAwait(false);
        await server.ChangeAsync(async () =>
        {
            foreach (var setting in settings)
                await setting.WriteAsync(server, move.WorkName, move.Target.Login, cancellationToken).ConfigureAwait(false);
            await server.ExecuteAsync($"revoke all on database {name} from {login}", cancellationToken).ConfigureAwait(false);
            await server.ExecuteAsync($"alter database {name} connection limit {source.ConnectionLimit}", cancellationToken).ConfigureAwait(false);
            var mark = new DatabaseMark(source.Mark.Text, [], DatabaseMark.Copied(move.Id, source.Rights));
            await DatabaseFence.CommentAsync(server, move.WorkName, mark, cancellationToken).ConfigureAwait(false);
            await server.ExecuteAsync($"alter database {name} rename to {ServerSession.Quote(move.Target.Name)}", cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }
}
