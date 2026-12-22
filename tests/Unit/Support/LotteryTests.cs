using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Support;

public sealed class LotteryTests
{
    [Fact]
    public async Task SupportsOddsCallbacksSequencesAndAsyncIsolation()
    {
        Assert.False(Lottery.Odds(0, 10).Choose());
        Assert.True(Lottery.Odds(10, 10).Choose());
        Assert.False(Lottery.Odds(0.0).Choose());
        Assert.True(Lottery.Odds(1.0).Choose());
        Assert.Equal(5, Lottery.Odds(0.5).Choose(5).Count);
        Assert.Equal(5, Lottery.Odds(1, 2).Choose(5).Count);

        var wins = 0;
        var losses = 0;
        var lottery = Lottery.Odds(1, 100)
            .Winner(() => wins++)
            .Loser(() => losses++);

        using (Lottery.ForceResultSequence([true, false, true], whenMissing: () => true))
        {
            Assert.Equal([true, false, true, true], lottery.Choose(4));
            Assert.Equal(3, wins);
            Assert.Equal(1, losses);
        }

        using (Lottery.ForceResultSequence([true]))
        {
            Assert.Equal(["win", "lose"], lottery.Choose(2, () => "win", () => "lose"));
        }

        var winTask = Task.Run(async () =>
        {
            using var scope = Lottery.AlwaysWin();
            await Task.Yield();
            var value = await lottery.ChooseAsync(
                _ => Task.FromResult("won"),
                _ => Task.FromResult("lost"),
                TestContext.Current.CancellationToken).ConfigureAwait(false);
            var flag = await lottery.ChooseAsync(
                _ => Task.CompletedTask,
                cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(false);
            return (value, flag);
        }, TestContext.Current.CancellationToken);

        var loseTask = Task.Run(async () =>
        {
            using var scope = Lottery.AlwaysLose();
            await Task.Yield();
            var lostCalled = false;
            var flag = await lottery.ChooseAsync(
                _ => Task.CompletedTask,
                _ =>
                {
                    lostCalled = true;
                    return Task.CompletedTask;
                },
                TestContext.Current.CancellationToken).ConfigureAwait(false);
            var value = await lottery.ChooseAsync(
                _ => Task.FromResult("won"),
                _ => Task.FromResult("lost"),
                TestContext.Current.CancellationToken).ConfigureAwait(false);
            return (value, flag, lostCalled);
        }, TestContext.Current.CancellationToken);

        var (winValue, winFlag) = await winTask.ConfigureAwait(true);
        var (loseValue, loseFlag, lostCalled) = await loseTask.ConfigureAwait(true);
        Assert.Equal("won", winValue);
        Assert.True(winFlag);
        Assert.Equal("lost", loseValue);
        Assert.False(loseFlag);
        Assert.True(lostCalled);

        using (var outer = Lottery.AlwaysWin())
        {
            using (Lottery.AlwaysLose())
                Assert.False(lottery.Choose());
            Assert.True(lottery.Choose());
            Lottery.DetermineResultsNormally();
            outer.Dispose();
        }
    }

    [Fact]
    public void ValidatesOddsAndArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Lottery.Odds(-1, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => Lottery.Odds(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Lottery.Odds(11, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => Lottery.Odds(-0.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Lottery.Odds(1.1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Lottery.Odds(double.NaN));

        var lottery = Lottery.Odds(1, 2);
        Assert.Throws<ArgumentOutOfRangeException>(() => lottery.Choose(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => lottery.Choose(-1, () => 1, () => 0));
        Assert.Throws<ArgumentNullException>(() => lottery.Winner(null!));
        Assert.Throws<ArgumentNullException>(() => lottery.Loser(null!));
        Assert.Throws<ArgumentNullException>(() => lottery.Choose<int>(null!, () => 0));
        Assert.Throws<ArgumentNullException>(() => lottery.Choose<int>(() => 1, null!));
        Assert.Throws<ArgumentNullException>(() => Lottery.Fix(null!));
        Assert.Throws<ArgumentNullException>(() => Lottery.ForceResultSequence(null!));
    }
}
