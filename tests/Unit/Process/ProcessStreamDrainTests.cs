using System.Diagnostics;
using Larasharp.Framework.Process;
using Larasharp.Framework.Process.Contracts;
using Xunit;

namespace Larasharp.Tests.Unit.Process;

public sealed class ProcessStreamDrainTests
{
    private static ProcessFactory CreateFactory() => new(new SystemProcessRunner());

    [Fact]
    public async Task ReturnsPromptlyWhenBackgroundGrandchildKeepsPipesOpenAfterExit()
    {
        var (result, elapsed) = await RunTimedAsync(
            TimeSpan.FromSeconds(30),
            "start /b \"\" ping -n 21 127.0.0.1 >nul & echo started",
            "sleep 20 & echo started");

        Assert.True(result.Successful);
        Assert.Contains("started", result.Output, StringComparison.Ordinal);
        Assert.True(elapsed < TimeSpan.FromSeconds(15), $"RunAsync took {elapsed}.");
    }

    [Fact]
    public async Task TimesOutPromptlyWhenOrphanedGrandchildKeepsPipesOpen()
    {
        var (_, elapsed) = await RunTimedAsync(
            TimeSpan.FromMilliseconds(750),
            "start /b \"\" ping -n 21 127.0.0.1 >nul & echo started & ping -n 31 127.0.0.1 >nul",
            "(sleep 20 &); echo started; sleep 30",
            expectTimeout: true);

        Assert.True(elapsed < TimeSpan.FromSeconds(15), $"RunAsync took {elapsed}.");
    }

    [Fact]
    public async Task KeepsDrainingAndRethrowsTheFirstOutputCallbackException()
    {
        var factory = CreateFactory();
        var token = TestContext.Current.CancellationToken;
        var command = OperatingSystem.IsWindows()
            ? "powershell -NoProfile -Command \"[Console]::Out.Write('a' * 200000)\""
            : "head -c 200000 /dev/zero | tr '\\0' 'a'";
        var calls = 0;

        var stopwatch = Stopwatch.StartNew();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            factory.Timeout(TimeSpan.FromSeconds(10)).RunAsync(command, (_, _) =>
            {
                var call = Interlocked.Increment(ref calls);
                throw new InvalidOperationException($"callback failure {call}");
            }, token));
        stopwatch.Stop();

        Assert.Equal("callback failure 1", error.Message);
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(8), $"RunAsync took {stopwatch.Elapsed}.");

        using var started = (InvokedProcess)factory.Timeout(TimeSpan.FromSeconds(10))
            .Start(command, (_, _) => throw new FormatException("started callback failure"));
        await Assert.ThrowsAsync<FormatException>(() => started.WaitAsync(token));
        Assert.Equal(200000, started.Output().Length);
    }

    private static async Task<(IProcessResult Result, TimeSpan Elapsed)> RunTimedAsync(
        TimeSpan timeout, string windowsCommand, string unixCommand, bool expectTimeout = false)
    {
        var command = OperatingSystem.IsWindows() ? windowsCommand : unixCommand;
        var pending = CreateFactory().Timeout(timeout);
        var token = TestContext.Current.CancellationToken;
        var stopwatch = Stopwatch.StartNew();
        if (!expectTimeout)
            return (await pending.RunAsync(command, cancellationToken: token).ConfigureAwait(true), stopwatch.Elapsed);

        var error = await Assert.ThrowsAsync<ProcessTimedOutException>(() => pending.RunAsync(command, cancellationToken: token)).ConfigureAwait(true);
        var elapsed = stopwatch.Elapsed;
        Assert.False(error.IsIdleTimeout);
        Assert.Contains("started", error.Result!.Output, StringComparison.Ordinal);
        return (error.Result, elapsed);
    }
}
