using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>Situations in which a step must stop, or must work without a part that a database normally has.</summary>
[Collection(CopyGroup.Name)]
public sealed class GuardTests(CopyServers servers)
{
    private const string TokenTable = "framework.revoked_tokens";

    [DatabaseFact]
    public async Task AWrongLoginIsFoundFirst()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        var (valid, server) = (move.Move, move.From);
        await RefuseAsync("'nobody' of the cell does not exist", () => InspectAsync("nobody")).ConfigureAwait(false);
        await RefuseAsync("of the control tool", () => InspectAsync(server.Control)).ConfigureAwait(false);
        await RefuseAsync("Give each cell its own login", () => InspectAsync(server.CellA)).ConfigureAwait(false);

        await server.RunAsync("postgres", $"alter role {server.Control} nocreatedb").ConfigureAwait(false);
        await RefuseAsync("may not create a database", () => InspectAsync(server.CellB)).ConfigureAwait(false);
        await server.RunAsync("postgres", $"alter role {server.Control} createdb").ConfigureAwait(false);

        await server.RunAsync("postgres", $"create database {move.Source}_own owner {server.CellA}").ConfigureAwait(false);
        await RefuseAsync("owns a database", () => InspectAsync(server.CellB)).ConfigureAwait(false);
        await server.RunAsync("postgres", $"drop database {move.Source}_own").ConfigureAwait(false);
        await move.AssertSourceWorksAsync().ConfigureAwait(false);

        Task InspectAsync(string login) => move.Copy.InspectAsync(valid with { Target = valid.Target with { Login = login } }, MoveCase.Token);
    }

    /// <summary>A pooler answers with a process ID of its own.</summary>
    [DatabaseFact]
    public async Task AConnectionPoolerIsRefused()
    {
        var move = await servers.CreateAsync(between: true, isSmall: true).ConfigureAwait(false);
        var pooler = new FakePooler(move.Move.Target.Server);
        await using var lifetime = pooler.ConfigureAwait(false);
        var hidden = move.Move with { Target = move.Move.Target with { Server = move.Move.Target.Server with { Host = "127.0.0.1", Port = pooler.Port } } };
        await RefuseAsync("connection pooler", () => move.Copy.InspectAsync(hidden, MoveCase.Token)).ConfigureAwait(false);
        await RefuseAsync("connection pooler", () => move.Copy.FenceAsync(hidden, MoveCase.Token)).ConfigureAwait(false);
        await move.AssertSourceWorksAsync().ConfigureAwait(false);
    }

    [DatabaseFact]
    public async Task ALongListOfReasonsIsCut()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        await move.From.RunAsync(move.Source, string.Join(';', Enumerable.Range(1, 12).Select(static number => $"create table public.foreign_{number} ()"))).ConfigureAwait(false);
        await RefuseAsync(" more reasons", () => move.Copy.InspectAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
    }

    /// <summary>The control login may not end the session of an administrator, so a person must do it.</summary>
    [DatabaseFact]
    public async Task ASessionOfAnAdministratorStopsTheFence()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        var session = new NpgsqlConnection(move.From.AddressOf(move.Source));
        await using (session.ConfigureAwait(false))
        {
            await session.OpenAsync(MoveCase.Token).ConfigureAwait(false);
            await RefuseAsync("may not end the session of the login 'postgres'", () => move.Copy.FenceAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
        }

        await RefuseAsync("Another move uses", () => move.Copy.InspectAsync(move.Move with { Id = Guid.CreateVersion7() }, MoveCase.Token)).ConfigureAwait(false);
        await move.CopyAllAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// A session that starts, also one of autovacuum, has no login yet, so the control login may not end it.
    /// Here a transaction of an administrator holds the same lock for longer.
    /// </summary>
    [DatabaseFact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The test makes the names itself.")]
    public async Task TheFenceWaitsForAStartingSession()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        var session = new NpgsqlConnection(move.From.AddressOf("postgres"));
        await using var lifetime = session.ConfigureAwait(false);
        await session.OpenAsync(MoveCase.Token).ConfigureAwait(false);
        using var start = new NpgsqlCommand($"begin; alter role {move.From.CellB} in database {move.Source} set work_mem = '9MB'", session);
        await start.ExecuteNonQueryAsync(MoveCase.Token).ConfigureAwait(false);

        var fence = move.Copy.FenceAsync(move.Move, MoveCase.Token);
        Assert.NotSame(fence, await Task.WhenAny(fence, Task.Delay(TimeSpan.FromSeconds(1), MoveCase.Token)).ConfigureAwait(false));
        using var end = new NpgsqlCommand("rollback", session);
        await end.ExecuteNonQueryAsync(MoveCase.Token).ConfigureAwait(false);
        await fence.ConfigureAwait(false);

        await move.CopyAllAsync().ConfigureAwait(false);
    }

    /// <summary>The check trusts neither a missing copy nor one that somebody opened for others.</summary>
    [DatabaseFact]
    public async Task ACheckNeedsAnUntouchedCopy()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        await move.CopyAllAsync().ConfigureAwait(false);
        await ChangeAsync($"grant connect on database {move.Target} to {servers.Reader}", $"revoke connect on database {move.Target} from {servers.Reader}", "changed after the copy").ConfigureAwait(false);
        await ChangeAsync($"grant temporary on database {move.Target} to {move.To.CellB}", $"revoke temporary on database {move.Target} from {move.To.CellB}", "changed after the copy").ConfigureAwait(false);
        await move.Copy.CheckAsync(move.Move, MoveCase.Token).ConfigureAwait(false);

        await move.To.RunAsync(move.Target, $"set role {move.To.CellB};{string.Join(';', Enumerable.Range(1, 12).Select(static number => $"create table public.added_{number} ()"))}").ConfigureAwait(false);
        await RefuseAsync(" more.", () => move.Copy.CheckAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
        await move.Copy.KeepAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await RefuseAsync("is not an unused copy", () => move.Copy.CheckAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);

        async Task ChangeAsync(string change, string undo, string reason)
        {
            await move.To.RunAsync("postgres", change, move.To.Control).ConfigureAwait(false);
            await RefuseAsync(reason, () => move.Copy.CheckAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
            await move.To.RunAsync("postgres", undo, move.To.Control).ConfigureAwait(false);
        }
    }

    /// <summary>The sort order C has no version. A killed dump left its files.</summary>
    [DatabaseFact]
    public async Task ADatabaseWithoutASortVersionMoves()
    {
        var move = await servers.CreateFromAsync("template0 locale 'C'").ConfigureAwait(false);
        await move.From.RunAsync(move.Source, $"grant create on schema public to {move.From.CellA}", move.From.Control).ConfigureAwait(false);
        await move.AskSourceAsync(RichSchema.Small).ConfigureAwait(false);
        var left = Path.Combine(servers.Dumps, $"larasharp-move-{move.Move.Id:N}");
        Directory.CreateDirectory(left);
        await File.WriteAllTextAsync(Path.Combine(left, "rows"), "a row", MoveCase.Token).ConfigureAwait(false);

        Assert.Empty((await move.Copy.InspectAsync(move.Move, MoveCase.Token).ConfigureAwait(false)).Warnings);
        await move.CopyAllAsync().ConfigureAwait(false);

        Assert.Equal(["C"], await move.To.RunAsync("postgres", $"select datcollate from pg_database where datname = '{move.Target}'").ConfigureAwait(false));
        Assert.False(Directory.Exists(left));
    }

    /// <summary>PostgreSQL needs these names from the operating system, also when another library sorts.</summary>
    [DatabaseFact]
    public async Task ALocaleThatTheOtherServerDoesNotHaveIsFoundFirst()
    {
        var move = await servers.CreateFromAsync(
            "template0 locale_provider icu icu_locale 'und' lc_collate 'de_DE.UTF-8' lc_ctype 'de_DE.UTF-8'", isBack: true).ConfigureAwait(false);
        await RefuseAsync("does not have the locale 'de_DE.UTF-8'", () => move.Copy.InspectAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
    }

    /// <summary>The operating system reads each of these names as one locale.</summary>
    [DatabaseTheory]
    [InlineData("en_US.UTF8")]
    [InlineData("en_US.utf-8")]
    public async Task AnotherSpellingOfALocaleIsNotMissing(string locale)
    {
        var move = await servers.CreateFromAsync($"template0 locale '{locale}'").ConfigureAwait(false);
        await move.Copy.InspectAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
    }

    /// <summary>A session that used a temporary table leaves its schema, and a crash of the server also leaves the table without its file.</summary>
    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OldTemporaryTablesStopNothing(bool between)
    {
        var move = await servers.CreateAsync(between, isSmall: true).ConfigureAwait(false);
        const string CountLost = "select count(*) from pg_class where relname = 'lost'";
        await using var pause = (await AutovacuumPause.StartAsync(move.From).ConfigureAwait(false)).ConfigureAwait(false);
        await move.From.RunAsync(move.Source, "create temporary table work (id integer)").ConfigureAwait(false);
        await move.From.RunAsync(move.Source, $"""
            create schema lost;
            create table lost.lost (id serial primary key, body text default 'x' check (body <> ''));
            create index on lost.lost (lower(body)) where body <> 'a';
            comment on table lost.lost is 'lost';
            create type lost.lost_state as enum ('a');
            grant select on lost.lost to {servers.Reader};
            alter table lost.lost force row level security, enable row level security;
            update pg_class set relpersistence = 't' where relnamespace = 'lost'::regnamespace;
            update pg_class set relfilenode = 4000000000 where relname = 'lost';
            set allow_system_table_mods = on;
            alter schema lost rename to pg_temp_9999
            """).ConfigureAwait(false);
        Assert.Equal(["1"], await move.From.RunAsync(move.Source, CountLost).ConfigureAwait(false));

        await move.FinishAsync().ConfigureAwait(false);

        Assert.Equal(["100"], await move.AskTargetAsync("select count(*) from notes").ConfigureAwait(false));
        Assert.Equal(between ? ["0"] : ["1"], await move.To.RunAsync(move.Target, CountLost).ConfigureAwait(false));
    }

    /// <summary>A process that slept during the way back must not close the tenant again, because nothing would open it.</summary>
    [DatabaseTheory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ALateFenceOfAnUndoneMoveIsRefused(bool between, bool isFenced)
    {
        var move = await servers.CreateAsync(between, isSmall: true).ConfigureAwait(false);
        var comment = await MoveCase.CommentOfAsync(move.From, move.Source).ConfigureAwait(false);
        if (isFenced)
            await move.Copy.FenceAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        for (var round = 0; round < 2; round++)
        {
            await move.Copy.UndoAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
            await RefuseAsync("was undone. Start a new move", () => move.Copy.FenceAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
            await RefuseAsync("was undone. Start a new move", () => move.Copy.InspectAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
            await RefuseAsync("did not close", () => move.Copy.CopyAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
            await move.AssertSourceWorksAsync().ConfigureAwait(false);
            Assert.Equal($"{comment}\nlarasharp move {move.Move.Id:D}: undone", await MoveCase.CommentOfAsync(move.From, move.Source).ConfigureAwait(false));
        }

        move.StartAgain();
        await move.FinishAsync().ConfigureAwait(false);
        Assert.Equal(comment, await MoveCase.CommentOfAsync(move.To, move.Target).ConfigureAwait(false));
    }

    /// <summary>Two attempts were undone, and then a process of the first one wakes up.</summary>
    [DatabaseFact]
    public async Task NoNoteOfAnUndoneMoveIsLost()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        var first = move.Move;
        for (var round = 0; round < 2; round++)
        {
            await move.Copy.FenceAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
            await move.Copy.UndoAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
            await RefuseAsync("was undone", () => move.Copy.FenceAsync(first, MoveCase.Token)).ConfigureAwait(false);
            move.StartAgain();
        }

        await move.Copy.FenceAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.Copy.UndoAsync(first, MoveCase.Token).ConfigureAwait(false);
        await move.Copy.CopyAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.Copy.UndoAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.AssertSourceWorksAsync().ConfigureAwait(false);
        await RefuseAsync("was undone", () => move.Copy.FenceAsync(first, MoveCase.Token)).ConfigureAwait(false);
    }

    /// <summary>The way back of a finished move opens the old database, and that ends the finished move too.</summary>
    [DatabaseFact]
    public async Task ALateFenceOfAMoveThatWentBackIsRefused()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        await move.CopyAllAsync().ConfigureAwait(false);
        await move.Copy.DropCopyAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.Copy.OpenAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await RefuseAsync("was undone", () => move.Copy.FenceAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
        await move.Copy.OpenAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.AssertSourceWorksAsync().ConfigureAwait(false);
    }

    /// <summary>Without the table, a token that was revoked in the new database would work again in the old one.</summary>
    [DatabaseFact]
    public async Task AMissingTableOfRevokedTokensIsNeverIgnored()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        await move.FinishAsync().ConfigureAwait(false);
        var back = await move.StartBackAsync().ConfigureAwait(false);
        await MoveCase.ChangeClosedAsync(move.From, move.Source, $"drop table {TokenTable}").ConfigureAwait(false);
        await RefuseAsync("1 revoked tokens would work again", CopyTokensAsync).ConfigureAwait(false);
        await MoveCase.AssertClosedAsync(move.From, move.Source, move.From.Control).ConfigureAwait(false);

        await MoveCase.ChangeClosedAsync(move.To, move.Target, $"drop table {TokenTable}").ConfigureAwait(false);
        await CopyTokensAsync().ConfigureAwait(false);

        Task CopyTokensAsync() => move.Copy.CopyRevokedTokensAsync(move.Move, back.Id, MoveCase.Token);
    }

    private static async Task RefuseAsync(string reason, Func<Task> step) =>
        Assert.Contains(reason, (await Assert.ThrowsAsync<TenancyException>(step).ConfigureAwait(false)).Message, StringComparison.Ordinal);
}
