using Larasharp.Framework.Tenancy.Exceptions;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>These tests have logins and databases of their own, because they take long and so run beside the other ones.</summary>
public sealed class KillTests(CopyServers servers) : IClassFixture<CopyServers>
{
    /// <summary>About half of the commands of the copy.</summary>
    private const int Half = 88;

    private const string Notes = "select count(*) from notes";

    /// <summary>
    /// The commands before which each step dies in one chain: of the fence, the copy, the check, the migrations and the end.
    /// Together the chains let every step die before every command.
    /// </summary>
    private static readonly Range[][] Chains =
    [
        [Range.All, Range.EndAt(Half), None, Range.All, Range.All],
        [None, Range.StartAt(Half), None, None, None],
        [None, None, Range.All, None, None],
    ];

    private static Range None => 0..0;

    /// <summary>Each step dies before its first command, then before its second one, and so on, and always goes on from what is left.</summary>
    [DatabaseFact]
    public async Task AKilledMoveGoesForward()
    {
        var ends = await Task.WhenAll(Chains.Select(chain => GoForwardAsync(between: false, chain, stride: 1))).ConfigureAwait(false);
        // A step that no chain follows to its end has commands that nobody tried.
        Assert.All(Enumerable.Range(0, Chains[0].Length), step => Assert.Contains(ends, end => end[step]));
    }

    /// <summary>One move survives all of these deaths together.</summary>
    [DatabaseFact]
    public Task AKilledMoveBetweenServersGoesForward() => GoForwardAsync(between: true, [.. Enumerable.Repeat(Range.All, 5)], stride: 3);

    /// <summary>Kills the steps of a new move. Returns for each step whether it died up to its last command.</summary>
    private async Task<bool[]> GoForwardAsync(bool between, Range[] ranges, int stride)
    {
        var move = await servers.CreateAsync(between, isSmall: true).ConfigureAwait(false);
        Func<Task>[] steps =
        [
            () => move.Copy.FenceAsync(move.Move, MoveCase.Token),
            () => move.Copy.CopyAsync(move.Move, MoveCase.Token),
            () => move.Copy.CheckAsync(move.Move, MoveCase.Token),
            () => move.MigrateAsync(),
            () => move.Copy.KeepAsync(move.Move, MoveCase.Token),
        ];
        var ends = new bool[steps.Length];
        foreach (var (index, step) in steps.Index())
        {
            (var commands, ends[index]) = await KillSwitch.RepeatAsync(step, ranges[index], stride, () => move.AssertOnePlaceAsync()).ConfigureAwait(false);
            if (ends[index])
                Assert.InRange(commands, 5, 300);
        }

        // A process that wakes up late must not touch the database that the tenant uses now.
        await Assert.ThrowsAsync<TenancyException>(steps[1]).ConfigureAwait(false);
        await Assert.ThrowsAsync<TenancyException>(() => move.Copy.DropCopyAsync(move.Move, MoveCase.Token)).ConfigureAwait(false);

        Assert.Equal(["100"], await move.AskTargetAsync(Notes).ConfigureAwait(false));
        await move.AskTargetAsync("select from prepared.done").ConfigureAwait(false);
        await MoveCase.AssertClosedAsync(move.From, move.Source, move.From.Control).ConfigureAwait(false);
        await move.AssertNothingLeftAsync().ConfigureAwait(false);

        await KillSwitch.RepeatAsync(() => move.Copy.DropSourceAsync(move.Move, MoveCase.Token), 1, () => Task.CompletedTask).ConfigureAwait(false);
        Assert.Empty(await move.From.RunAsync("postgres", $"select 1 from pg_database where datname = '{move.Source}'").ConfigureAwait(false));
        Assert.Equal(["100"], await move.AskTargetAsync(Notes).ConfigureAwait(false));
        await move.AssertNothingLeftAsync().ConfigureAwait(false);
        return ends;
    }
}
