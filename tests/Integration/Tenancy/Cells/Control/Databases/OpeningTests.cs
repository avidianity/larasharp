using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;
using System.Net.Sockets;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>When the login of a cell can use a database, and with which rights.</summary>
[Collection(CopyGroup.Name)]
public sealed class OpeningTests(CopyServers servers)
{
    private const string Migrate = "create schema made; create table made.rows (); create temporary table work (); insert into notes (body) values ('prepared')";

    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyThePreparationAndTheEndLetTheCellIn(bool between)
    {
        var move = await servers.CreateAsync(between, isSmall: true).ConfigureAwait(false);
        await move.CopyAllAsync().ConfigureAwait(false);
        await AssertClosedAsync(move).ConfigureAwait(false);

        await move.PrepareAsync(_ => move.AskTargetAsync(Migrate)).ConfigureAwait(false);
        await AssertClosedAsync(move).ConfigureAwait(false);

        for (var round = 0; round < 2; round++)
        {
            await move.Copy.KeepAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
            Assert.Equal(["101"], await move.AskTargetAsync("select count(*) from notes").ConfigureAwait(false));
        }

        foreach (var step in (Func<Task>[])[
            () => move.Copy.UndoAsync(move.Move, MoveCase.Token),
            () => move.Copy.DropCopyAsync(move.Move, MoveCase.Token),
            () => move.PrepareAsync(static _ => Task.CompletedTask),
        ])
        {
            Assert.Contains("not an unused copy", (await Assert.ThrowsAsync<TenancyException>(step).ConfigureAwait(false)).Message, StringComparison.Ordinal);
        }

        Assert.Equal(["101"], await move.AskTargetAsync("select count(*) from notes").ConfigureAwait(false));
    }

    /// <summary>The login has the same rights after each way, and no other one.</summary>
    [DatabaseTheory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task TheRightsOnTheDatabaseStay(bool between, bool canCreate)
    {
        var move = await servers.CreateAsync(between, isSmall: true).ConfigureAwait(false);
        if (!canCreate)
            await move.From.RunAsync("postgres", $"revoke create on database {move.Source} from {move.From.CellA}; revoke temporary on database {move.Source} from public", move.From.Control).ConfigureAwait(false);
        var expected = canCreate ? "CONNECT CREATE TEMPORARY" : "CONNECT";
        var made = 0;
        await AssertRightsAsync(move.From, move.Source, move.From.CellA).ConfigureAwait(false);

        await move.Copy.FenceAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.Copy.UndoAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await AssertRightsAsync(move.From, move.Source, move.From.CellA).ConfigureAwait(false);

        move.StartAgain();
        await move.FinishAsync().ConfigureAwait(false);
        await AssertRightsAsync(move.To, move.Target, move.To.CellB).ConfigureAwait(false);

        var back = await move.StartBackAsync().ConfigureAwait(false);
        await move.Copy.CopyRevokedTokensAsync(move.Move, back.Id, MoveCase.Token).ConfigureAwait(false);
        await move.Copy.OpenAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await AssertRightsAsync(move.From, move.Source, move.From.CellA).ConfigureAwait(false);

        async Task AssertRightsAsync(CopyServer server, string database, string login)
        {
            Assert.Equal(expected, await MoveCase.RightsOfAsync(server, database, login).ConfigureAwait(false));
            var create = server.RunAsync(database, $"create schema made_{made++}", login);
            if (canCreate)
                await create.ConfigureAwait(false);
            else
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => create).ConfigureAwait(false)).SqlState);
        }
    }

    /// <summary>The work fails, the caller cancels, or the work takes too long and ignores its token.</summary>
    [DatabaseFact]
    public async Task AFailedPreparationClosesTheCopy()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        await move.CopyAllAsync().ConfigureAwait(false);

        await Assert.ThrowsAsync<InvalidDataException>(() => move.PrepareAsync(static _ => throw new InvalidDataException())).ConfigureAwait(false);
        await AssertClosedAsync(move).ConfigureAwait(false);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(MoveCase.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move.Copy.PrepareAsync(move.Move, async token =>
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
        }, TimeSpan.FromMinutes(1), stop.Token)).ConfigureAwait(false);
        await AssertClosedAsync(move).ConfigureAwait(false);

        var forever = new TaskCompletionSource();
        var refusal = await Assert.ThrowsAsync<TenancyException>(
            () => move.Copy.PrepareAsync(move.Move, _ => forever.Task, TimeSpan.FromMilliseconds(200), MoveCase.Token)).ConfigureAwait(false);
        Assert.Contains("took longer than", refusal.Message, StringComparison.Ordinal);
        await AssertClosedAsync(move).ConfigureAwait(false);

        await move.PrepareAsync(_ => move.AskTargetAsync(Migrate)).ConfigureAwait(false);
        await move.Copy.UndoAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.AssertSourceWorksAsync().ConfigureAwait(false);
    }

    /// <summary>A killed attempt left the copy open, and its program still writes and connects again after each failure.</summary>
    [DatabaseFact]
    public async Task AProgramOfAKilledAttemptWritesNothingAfterTheStep()
    {
        var move = await servers.CreateAsync(between: true, isSmall: true).ConfigureAwait(false);
        await move.CopyAllAsync().ConfigureAwait(false);
        await move.To.RunAsync("postgres", $"grant connect, create on database {move.Target} to {move.To.CellB}", move.To.Control).ConfigureAwait(false);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(MoveCase.Token);
        var written = 0;
        var programs = Enumerable.Range(0, 4).Select(_ => Task.Run(WriteAsync)).ToArray();
        while (Volatile.Read(ref written) < 5)
            await Task.Delay(10, MoveCase.Token).ConfigureAwait(false);

        await move.PrepareAsync(static token => Task.Delay(TimeSpan.FromMilliseconds(300), token)).ConfigureAwait(false);

        var rows = await CountAsync().ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromMilliseconds(500), MoveCase.Token).ConfigureAwait(false);
        Assert.Equal(rows, await CountAsync().ConfigureAwait(false));
        Assert.Empty(await move.To.RunAsync("postgres", $"select pid from pg_stat_activity where datname = '{move.Target}' and usename = '{move.To.CellB}' and state is not null").ConfigureAwait(false));
        await stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(programs).ConfigureAwait(false);

        Task<string[]> CountAsync() => move.To.RunAsync(move.Target, "select count(*) from public.notes", move.To.Control);

        async Task WriteAsync()
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await move.AskTargetAsync("insert into notes (body) values ('late'); select pg_sleep(0.05)::text").ConfigureAwait(false);
                    Interlocked.Increment(ref written);
                }
                catch (Exception error) when (error is NpgsqlException or SocketException)
                {
                    await Task.Delay(5).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>A role that has the right gives it to its members, so the step must not say that the copy is closed.</summary>
    [DatabaseFact]
    public async Task ARoleThatOpensTheCopyIsRefused()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        await move.CopyAllAsync().ConfigureAwait(false);
        await move.To.RunAsync("postgres", $"grant connect on database {move.Target} to {servers.Reader}; grant {servers.Reader} to {move.To.CellB}").ConfigureAwait(false);
        var refusal = await Assert.ThrowsAsync<TenancyException>(() => move.PrepareAsync(static _ => throw new InvalidDataException())).ConfigureAwait(false);
        await move.To.RunAsync("postgres", $"revoke {servers.Reader} from {move.To.CellB}; revoke connect on database {move.Target} from {servers.Reader}").ConfigureAwait(false);
        Assert.Contains($"still has rights on database '{move.Target}'", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(servers.Reader, refusal.Message, StringComparison.Ordinal);
    }

    private static async Task AssertClosedAsync(MoveCase move)
    {
        Assert.Equal("", await MoveCase.RightsOfAsync(move.To, move.Target, move.To.CellB).ConfigureAwait(false));
        await MoveCase.AssertClosedAsync(move.To, move.Target, move.To.CellB).ConfigureAwait(false);
    }
}
