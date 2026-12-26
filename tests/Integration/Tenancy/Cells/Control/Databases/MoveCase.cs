using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases.Moves;
using Npgsql;
using System.Security.Cryptography;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>One move of one new database, and what a test asks about it.</summary>
internal sealed class MoveCase
{
    private const string Rows = "select count(*) from framework.revoked_tokens";

    private MoveCase(CopyServers servers, CopyServer from, CopyServer to, TenantDatabaseMove move)
    {
        From = from;
        To = to;
        Move = move;
        Copy = servers.CreateCopy();
    }

    internal static CancellationToken Token => TestContext.Current.CancellationToken;

    internal CopyServer From { get; }

    internal CopyServer To { get; }

    internal TenantDatabaseMove Move { get; private set; }

    internal ITenantDatabaseCopy Copy { get; }

    internal string Source => Move.Source.Name;

    internal string Target => Move.Target.Name;

    internal static async Task<MoveCase> CreateAsync(CopyServers servers, CopyServer from, CopyServer to, string template)
    {
        var name = $"t_{RandomNumberGenerator.GetHexString(10, lowercase: true)}";
        await from.RunAsync("postgres", $"""
            create database {name} template {template} connection limit 90;
            revoke connect on database {name} from public;
            grant connect, create on database {name} to {from.CellA};
            alter database {name} set search_path = public, framework, "Odd, Name";
            alter database {name} set datestyle = 'SQL, DMY';
            alter role {from.CellA} in database {name} set work_mem = '8MB';
            comment on database {name} is 'It''s the \ first
            line'
            """, from.Control).ConfigureAwait(false);
        var id = Guid.CreateVersion7();
        return new MoveCase(servers, from, to, new TenantDatabaseMove(id, from.Open(name, from.CellA), to.Open($"{name}_copy", to.CellB)));
    }

    /// <summary>Starts another attempt, which has its own id and its own name for the copy.</summary>
    internal void StartAgain() => Move = Move with
    {
        Id = Guid.CreateVersion7(),
        Target = To.Open($"{Source}_{RandomNumberGenerator.GetHexString(6, lowercase: true)}", To.CellB),
    };

    internal async Task CopyAllAsync()
    {
        await Copy.InspectAsync(Move, Token).ConfigureAwait(false);
        await Copy.FenceAsync(Move, Token).ConfigureAwait(false);
        await Copy.CopyAsync(Move, Token).ConfigureAwait(false);
        await Copy.CheckAsync(Move, Token).ConfigureAwait(false);
    }

    /// <summary>Does the whole move, so the tenant uses the copy.</summary>
    internal async Task FinishAsync()
    {
        await CopyAllAsync().ConfigureAwait(false);
        await Copy.KeepAsync(Move, Token).ConfigureAwait(false);
    }

    /// <summary>Lets the new cell into the copy while the work runs.</summary>
    internal Task PrepareAsync(Func<CancellationToken, Task> work) => Copy.PrepareAsync(Move, work, TimeSpan.FromMinutes(1), Token);

    /// <summary>Works in the copy as the new cell does before the switch.</summary>
    internal Task MigrateAsync() => PrepareAsync(_ => AskTargetAsync("create schema if not exists prepared; create table if not exists prepared.done ()"));

    /// <summary>Starts the way back of a finished move, so both databases are closed.</summary>
    internal async Task<TenantDatabaseMove> StartBackAsync()
    {
        var back = new TenantDatabaseMove(Guid.CreateVersion7(), Move.Target, Move.Source);
        await Copy.FenceAsync(back, Token).ConfigureAwait(false);
        return back;
    }

    /// <summary>An administrator changes a closed database.</summary>
    internal static async Task ChangeClosedAsync(CopyServer server, string database, string sql)
    {
        await server.RunAsync("postgres", $"alter database {database} allow_connections true").ConfigureAwait(false);
        await server.RunAsync(database, sql).ConfigureAwait(false);
        await server.RunAsync("postgres", $"alter database {database} allow_connections false").ConfigureAwait(false);
    }

    /// <summary>Gets the rights that a login has on a database, on whatever way.</summary>
    internal static async Task<string> RightsOfAsync(CopyServer server, string database, string login) => (await server.RunAsync(
        "postgres", $"select coalesce(string_agg(name, ' ' order by name), '') from unnest(array['CONNECT', 'CREATE', 'TEMPORARY']) as name where has_database_privilege('{login}', '{database}', name)").ConfigureAwait(false)).Single();

    internal Task<string[]> AskSourceAsync(string sql) => From.RunAsync(Source, sql, From.CellA);

    internal Task<string[]> AskTargetAsync(string sql) => To.RunAsync(Target, sql, To.CellB);

    /// <summary>Proves that a login cannot use a database.</summary>
    internal static async Task AssertClosedAsync(CopyServer server, string database, string login)
    {
        var refusal = await Assert.ThrowsAsync<PostgresException>(() => server.RunAsync(database, "select 1", login)).ConfigureAwait(false);
        Assert.Contains(refusal.SqlState, (string[])[PostgresErrorCodes.InsufficientPrivilege, PostgresErrorCodes.ObjectNotInPrerequisiteState]);
    }

    /// <summary>Proves that the tenant works again as before the move, and that the move left nothing behind.</summary>
    internal async Task AssertSourceWorksAsync()
    {
        Assert.Equal(["1"], await AskSourceAsync(Rows).ConfigureAwait(false));
        Assert.DoesNotMatch("larasharp move .*: (source|copy)", await CommentOfAsync(From, Source).ConfigureAwait(false));
        await AssertNothingLeftAsync().ConfigureAwait(false);
        Assert.Empty(await To.RunAsync("postgres", $"select 1 from pg_database where datname = '{Target}'").ConfigureAwait(false));
    }

    /// <summary>Proves that no working database and no session of the move exists.</summary>
    internal async Task AssertNothingLeftAsync()
    {
        foreach (var server in (CopyServer[])[From, To])
        {
            Assert.Empty(await server.RunAsync("postgres", $"select datname from pg_database where datname like 'larasharp%{Move.Id:N}%'").ConfigureAwait(false));
            Assert.Empty(await server.RunAsync("postgres", $"select rolname from pg_roles where rolname like 'larasharp%{Move.Id:N}%'").ConfigureAwait(false));
            await AssertNoSessionAsync(server).ConfigureAwait(false);
        }
    }

    /// <summary>PostgreSQL needs a moment to end the session of a connection that closed. This ends none itself.</summary>
    private async Task AssertNoSessionAsync(CopyServer server)
    {
        var start = TimeProvider.System.GetTimestamp();
        string[] sessions;
        do
        {
            sessions = await server.RunAsync(
                "postgres", $"select pid, state, query from pg_stat_activity where application_name = 'larasharp-move-{Move.Id:N}'").ConfigureAwait(false);
            if (sessions.Length == 0)
                return;
            await Task.Delay(TimeSpan.FromMilliseconds(50), Token).ConfigureAwait(false);
        }
        while (TimeProvider.System.GetElapsedTime(start) < TimeSpan.FromSeconds(10));
        Assert.Empty(sessions);
    }

    internal static async Task<string> CommentOfAsync(CopyServer server, string database) => (await server.RunAsync(
        "postgres", $"select coalesce(shobj_description(oid, 'pg_database'), '') from pg_database where datname = '{database}'").ConfigureAwait(false)).Single();

    /// <summary>Proves that no two cells can write for one tenant.</summary>
    internal async Task AssertOnePlaceAsync()
    {
        var old = await CanConnectAsync(From, Source, From.CellA).ConfigureAwait(false);
        var made = await CanConnectAsync(To, Target, To.CellB).ConfigureAwait(false);
        Assert.False(old && made);
    }

    private static async Task<bool> CanConnectAsync(CopyServer server, string database, string login) => (await server.RunAsync(
        "postgres", $"select 1 from pg_database where datname = '{database}' and datallowconn and has_database_privilege('{login}', oid, 'CONNECT')").ConfigureAwait(false)).Length > 0;
}
