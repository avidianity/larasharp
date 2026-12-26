using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;
using Npgsql;
using System.Net.Sockets;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

[Collection(CopyGroup.Name)]
public sealed class StepTests(CopyServers servers)
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);

    /// <summary>The server of this test does not wait for its log, so a crash would undo a change that the tool already built on.</summary>
    [DatabaseFact]
    public async Task ASessionWaitsForTheLogOfTheServer()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        const string Setting = "select setting, reset_val from pg_catalog.pg_settings where name = 'synchronous_commit'";
        var session = await ServerSession.OpenAsync(move.Move.Source.Server with { Database = "postgres" }, move.Move.Id, MoveCase.Token).ConfigureAwait(false);
        await using var lifetime = session.ConfigureAwait(false);
        Assert.Equal("on/off", await session.ReadAsync(Setting, MoveCase.Token).ConfigureAwait(false));
    }

    /// <summary>A program of the cell ignores the drain, writes all the time, and connects again after each failure.</summary>
    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWriterThatDoesNotStopLosesNoRow(bool between)
    {
        var move = await servers.CreateAsync(between, isSmall: true).ConfigureAwait(false);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(MoveCase.Token);
        var written = 0;
        var refused = 0;
        var writers = Enumerable.Range(0, 4).Select(_ => Task.Run(WriteAsync)).ToArray();
        await WaitAsync(() => Volatile.Read(ref written) > 20).ConfigureAwait(false);

        await move.CopyAllAsync().ConfigureAwait(false);
        await move.Copy.KeepAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await WaitAsync(() => Volatile.Read(ref refused) > 20).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(writers).ConfigureAwait(false);

        var copied = int.Parse((await move.AskTargetAsync("select count(*) from notes where body = 'late'").ConfigureAwait(false)).Single(), System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(copied, written, written + writers.Length);

        async Task WriteAsync()
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var connection = new NpgsqlConnection(move.From.AddressOf(move.Source, move.From.CellA));
                    await using var lifetime = connection.ConfigureAwait(false);
                    await connection.OpenAsync(MoveCase.Token).ConfigureAwait(false);
                    using var command = new NpgsqlCommand("insert into public.notes (body) values ('late')", connection);
                    for (var row = 0; row < 50 && !stop.IsCancellationRequested; row++)
                    {
                        await command.ExecuteNonQueryAsync(MoveCase.Token).ConfigureAwait(false);
                        Interlocked.Increment(ref written);
                    }
                }
                catch (Exception error) when (error is NpgsqlException or SocketException)
                {
                    Interlocked.Increment(ref refused);
                    await Task.Delay(20).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>A killed process left a session that still works, for example the one of a dump.</summary>
    [DatabaseFact]
    public async Task TheNextStepEndsTheSessionsOfAKilledOne()
    {
        var move = await servers.CreateAsync(between: true, isSmall: true).ConfigureAwait(false);
        await move.Copy.FenceAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        var late = new List<NpgsqlConnection>();
        foreach (var (server, database) in ((CopyServer, string)[])[(move.From, move.Source), (move.To, "postgres")])
        {
            var address = new NpgsqlConnectionStringBuilder(server.AddressOf(database, server.Control)) { ApplicationName = $"larasharp-move-{move.Move.Id:N}" };
            late.Add(new NpgsqlConnection(address.ConnectionString));
            await late[^1].OpenAsync(MoveCase.Token).ConfigureAwait(false);
        }

        await move.Copy.CopyAsync(move.Move, MoveCase.Token).ConfigureAwait(false);

        foreach (var connection in late)
        {
            await using var lifetime = connection.ConfigureAwait(false);
            using var command = new NpgsqlCommand("select 1", connection);
            await Assert.ThrowsAnyAsync<NpgsqlException>(() => command.ExecuteNonQueryAsync(MoveCase.Token)).ConfigureAwait(false);
        }

        await move.Copy.CheckAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
    }

    /// <summary>The driver reports it as a wrong use of the connection, and that would tell the operator nothing.</summary>
    [DatabaseFact]
    public async Task AQueryAfterTheLossIsExplained()
    {
        var move = await servers.CreateAsync(between: false, isSmall: true).ConfigureAwait(false);
        var session = await ServerSession.OpenAsync(move.Move.Source.Server with { Database = "postgres" }, move.Move.Id, MoveCase.Token).ConfigureAwait(false);
        await using var lifetime = session.ConfigureAwait(false);
        await move.From.RunAsync("postgres", $"select pg_terminate_backend({session.Server.ProcessId}, 10000)").ConfigureAwait(false);
        await Assert.ThrowsAnyAsync<NpgsqlException>(() => session.ExecuteAsync("select 1", MoveCase.Token)).ConfigureAwait(false);

        foreach (var use in (Func<Task>[])[
            () => session.ExecuteAsync("select 1", MoveCase.Token),
            () => session.ReadAsync("select ''", MoveCase.Token),
            () => session.ListAsync("copy_prepared", MoveCase.Token, ("name", move.Source)),
            () => session.ChangeAsync(() => Task.CompletedTask, MoveCase.Token),
        ])
        {
            Assert.Contains("lost its connection to the server", (await Assert.ThrowsAsync<TenancyException>(use).ConfigureAwait(false)).Message, StringComparison.Ordinal);
        }
    }

    /// <summary>Each change to the copy adds one name to the message, and never a value.</summary>
    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheCheckFindsEachDifference(bool between)
    {
        var move = await servers.CreateAsync(between).ConfigureAwait(false);
        await move.CopyAllAsync().ConfigureAwait(false);
        (string Sql, string Name)[] changes =
        [
            ("update customers set ratio = ratio + 1e-15 where id = 105", "the rows of public.customers"),
            ("select nextval('unused')", "the value of the sequence public.unused"),
            ("select lo_put(424242, 1500000, 'x')", "the content of the large objects"),
            ("alter table orders disable trigger orders_touch", "trigger orders_touch on public.orders"),
            ($"alter table scratch owner to {move.To.Control}", "table public.scratch"),
            ($"grant truncate on customers to {servers.Reader}", "the right TRUNCATE"),
            ($"alter database {move.Target} set search_path = public", "the setting search_path"),
            ($"create table more (); alter table more owner to {move.To.CellB}", "table public.more (added)"),
            ("drop view guarded", "view public.guarded (missing)"),
        ];
        await FindEachAsync(move, changes).ConfigureAwait(false);

        await move.Copy.DropCopyAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.Copy.OpenAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        Assert.Equal(["3004"], await move.AskSourceAsync("select count(*) from customers").ConfigureAwait(false));
    }

    /// <summary>Parts that belong to another object, such as the values of a type, are compared on their own.</summary>
    [DatabaseFact]
    public async Task TheCheckFindsEachChangedPart()
    {
        var move = await servers.CreateAsync(between: false).ConfigureAwait(false);
        await move.CopyAllAsync().ConfigureAwait(false);
        await FindEachAsync(move, [
            ("alter type state add value 'late'", "value 'late' of public.state (added)"),
            ("alter policy readers on orders to public", "role of policy readers on public.orders"),
            ("alter text search configuration mine drop mapping for email", "mapping of search configuration public.mine"),
            ("alter table child no inherit parent", "parent public.parent of public.child (missing)"),
            ("alter sequence unused increment 9", "definition of sequence public.unused"),
            ("alter table orders cluster on orders_pkey", "definition of index public.orders_pkey"),
            ("alter table customers drop constraint amount_ok", "constraint amount_ok on public.customers (missing)"),
            ("comment on column customers.name is 'other'", "comment of table column public.customers.name"),
            ("alter extension hstore set schema framework", "extension hstore"),
        ]).ConfigureAwait(false);
    }

    internal static async Task FindEachAsync(MoveCase move, IEnumerable<(string Sql, string Name)> changes)
    {
        foreach (var (sql, name) in changes)
        {
            await move.To.RunAsync(move.Target, $"set search_path = public; {sql}").ConfigureAwait(false);
            var refusal = await Assert.ThrowsAsync<TenancyException>(() => move.Copy.CheckAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);
            Assert.Contains(name, refusal.Message, StringComparison.Ordinal);
            // A new owner changes so many rights that the message would hide the next names.
            await move.To.RunAsync(move.Target, $"alter table scratch owner to {move.To.CellB}").ConfigureAwait(false);
        }
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        var start = TimeProvider.System.GetTimestamp();
        while (!condition())
        {
            Assert.True(TimeProvider.System.GetElapsedTime(start) < Soon, "The condition did not come true.");
            await Task.Delay(10, MoveCase.Token).ConfigureAwait(false);
        }
    }
}
