using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Databases;

/// <summary>These tests have logins and databases of their own, because they take long and so run beside the other ones.</summary>
public sealed class KillBackTests(CopyServers servers) : IClassFixture<CopyServers>
{
    /// <summary>The way back works from every point of the way forward.</summary>
    [DatabaseTheory]
    [InlineData(false, 5)]
    [InlineData(true, 11)]
    public async Task AKilledMoveGoesBack(bool between, int stride)
    {
        const int chains = 3;
        var commands = await Task.WhenAll(Enumerable.Range(0, chains).Select(chain => GoBackAsync(between, chain * stride, chains * stride))).ConfigureAwait(false);
        Assert.True(commands.Max() > stride * 5);

        var move = await servers.CreateAsync(between, isSmall: true).ConfigureAwait(false);
        await KillSwitch.RepeatAsync(() => move.Copy.DropCopyAsync(move.Move, MoveCase.Token), 1, () => Task.CompletedTask).ConfigureAwait(false);
        await KillSwitch.RepeatAsync(() => move.Copy.OpenAsync(move.Move, MoveCase.Token), 1, () => Task.CompletedTask).ConfigureAwait(false);
        await move.AssertSourceWorksAsync().ConfigureAwait(false);

        move.StartAgain();
        await move.CopyAllAsync().ConfigureAwait(false);
        await KillSwitch.RepeatAsync(() => move.Copy.UndoAsync(move.Move, MoveCase.Token), 1, () => Task.CompletedTask).ConfigureAwait(false);
        await move.AssertSourceWorksAsync().ConfigureAwait(false);
        Assert.Equal(["100"], await move.AskSourceAsync("select count(*) from notes").ConfigureAwait(false));
    }

    /// <summary>A finished move goes back with the sign-outs that the new cell wrote.</summary>
    [DatabaseTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABackBringsTheRevokedTokens(bool between)
    {
        var move = await servers.CreateAsync(between, isSmall: true).ConfigureAwait(false);
        await move.FinishAsync().ConfigureAwait(false);
        await move.AskTargetAsync("""
            insert into framework.revoked_tokens values ('new', '2031-01-01 00:00:00.123456+00');
            update framework.revoked_tokens set expires_at = '2032-01-01 00:00:00+00' where token_id = 'old'
            """).ConfigureAwait(false);

        var back = await move.StartBackAsync().ConfigureAwait(false);
        await KillSwitch.RepeatAsync(
            () => move.Copy.CopyRevokedTokensAsync(move.Move, back.Id, MoveCase.Token), 1, () => move.AssertOnePlaceAsync()).ConfigureAwait(false);
        await move.Copy.OpenAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
        await move.Copy.DropSourceAsync(back, MoveCase.Token).ConfigureAwait(false);

        Assert.Equal(["new 2031-01-01 00:00:00.123456", "old 2032-01-01 00:00:00"], await move.AskSourceAsync(
            "select token_id, to_char(expires_at at time zone 'UTC', 'YYYY-MM-DD HH24:MI:SS') || rtrim(to_char(expires_at, '.US'), '.0') from framework.revoked_tokens order by 1").ConfigureAwait(false));
        Assert.Empty(await move.To.RunAsync("postgres", $"select 1 from pg_database where datname = '{move.Target}'").ConfigureAwait(false));
    }

    /// <summary>Kills a move and takes it back, again and again and each time later, until it ends. Returns the number of its commands.</summary>
    private async Task<int> GoBackAsync(bool between, int commands, int stride)
    {
        var move = await servers.CreateAsync(between, isSmall: true).ConfigureAwait(false);
        bool survived;
        do
        {
            survived = await KillSwitch.SurvivesAsync(commands, async () =>
            {
                await move.CopyAllAsync().ConfigureAwait(false);
                await move.MigrateAsync().ConfigureAwait(false);
            }).ConfigureAwait(false);
            await move.Copy.UndoAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
            await move.Copy.UndoAsync(move.Move, MoveCase.Token).ConfigureAwait(false);
            await move.AssertSourceWorksAsync().ConfigureAwait(false);
            move.StartAgain();
            commands += stride;
        }
        while (!survived);

        return commands;
    }
}
