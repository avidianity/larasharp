using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

[Collection(CopyGroup.Name)]
public sealed class CopyTests(CopyServers servers)
{
    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMoveBringsEveryKindOfObject(bool between)
    {
        var move = await servers.CreateAsync(between).ConfigureAwait(false);

        var report = await move.Copy.InspectAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        Assert.Equal(between, report.IsBetweenServers);
        Assert.InRange(report.Size, 1_000_000, 100_000_000);
        Assert.Equal(["3004"], await move.AskSourceAsync("select count(*) from customers").ConfigureAwait(false));

        await move.Copy.FenceAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await MoveCase.AssertClosedAsync(move.From, move.Source, move.From.CellA).ConfigureAwait(false);
        await move.Copy.CopyAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.Copy.CheckAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.Copy.KeepAsync(move.Move, MoveCase.Token).ConfigureAwait(false);

        Assert.Equal(["3004"], await move.AskTargetAsync("select count(*) from customers").ConfigureAwait(false));
        await MoveCase.AssertClosedAsync(move.From, move.Source, move.From.Control).ConfigureAwait(false);
        await MoveCase.AssertClosedAsync(move.To, move.Target, move.To.CellA).ConfigureAwait(false);
        await move.AssertNothingLeftAsync().ConfigureAwait(false);
        Assert.Empty(Directory.GetFileSystemEntries(servers.Dumps));
    }
}
