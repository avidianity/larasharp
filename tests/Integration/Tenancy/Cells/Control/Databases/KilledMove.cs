using Larasharp.Framework.Tenancy.Exceptions;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>Takes a new move to its end, although its steps die again and again.</summary>
internal static class KilledMove
{
    private const string Notes = "select count(*) from notes";

    /// <summary>Kills the steps of a new move. Returns for each step whether it died up to its last command.</summary>
    internal static async Task<bool[]> GoForwardAsync(CopyServers servers, bool between, Range[] ranges, int stride)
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
