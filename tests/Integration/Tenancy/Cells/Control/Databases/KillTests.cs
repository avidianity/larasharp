using Larasharp.Framework.Tenancy.Exceptions;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>These tests have logins and databases of their own, because they take long and so run beside the other ones.</summary>
public sealed class KillTests(CopyServers servers) : IClassFixture<CopyServers>
{
    private const string Notes = "select count(*) from notes";

    /// <summary>Each step dies before its first command, then before its second one, and so on, and always goes on from what is left.</summary>
    [DatabaseTheory]
    [InlineData(false, 1)]
    [InlineData(true, 3)]
    public async Task AKilledMoveGoesForward(bool between, int stride)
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
        foreach (var step in steps)
            Assert.InRange(await KillSwitch.RepeatAsync(step, stride, () => move.AssertOnePlaceAsync()).ConfigureAwait(false), 5, 300);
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
    }
}
