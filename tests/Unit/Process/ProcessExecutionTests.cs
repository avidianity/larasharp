using System.Collections.Concurrent;
using System.ComponentModel;
using Larasharp.Framework.Process;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Process;

public sealed class ProcessExecutionTests
{
    private static ProcessFactory CreateFactory() => new(new SystemProcessRunner());

    [Fact]
    public async Task RunsDotnetVersionViaShellAndArgvAndStreamsOutput()
    {
        var factory = CreateFactory();
        var token = TestContext.Current.CancellationToken;
        var chunks = new ConcurrentQueue<(ProcessOutputType Type, string Data)>();

        var shellResult = await factory.RunAsync("dotnet --version", (type, data) => chunks.Enqueue((type, data)), token);
        Assert.True(shellResult.Successful);
        Assert.False(shellResult.Failed);
        Assert.Equal(0, shellResult.ExitCode);
        Assert.Equal("dotnet --version", shellResult.Command);
        Assert.True(shellResult.SeeInOutput("."));
        Assert.False(shellResult.SeeInErrorOutput("fatal"));
        Assert.Same(shellResult, shellResult.Throw());
        Assert.Same(shellResult, shellResult.ThrowIf(true));
        Assert.NotEmpty(chunks);

        var argvResult = await factory.RunAsync("dotnet", ["--version"], cancellationToken: token);
        Assert.True(argvResult.Successful);
        Assert.Equal("dotnet --version", argvResult.Command);
        Assert.Equal(shellResult.Output.Trim(), argvResult.Output.Trim());

        var quietChunks = new ConcurrentQueue<string>();
        var quietResult = await factory.Quietly()
            .WithArguments("dotnet", "--version")
            .RunAsync((_, data) => quietChunks.Enqueue(data), token);
        Assert.True(quietResult.Successful);
        Assert.Equal(shellResult.Output.Trim(), quietResult.Output.Trim());
        Assert.Empty(quietChunks);
    }

    [Fact]
    public async Task ArgvExecutionPreventsShellInjection()
    {
        var factory = CreateFactory();
        var token = TestContext.Current.CancellationToken;
        using var workspace = new TempWorkspace();
        var marker = workspace.PathOf("inject-marker.txt");
        var payload = OperatingSystem.IsWindows()
            ? $"& echo injected > \"{marker}\""
            : $"; touch \"{marker}\"";

        var result = await factory.RunAsync("dotnet", [payload], cancellationToken: token);
        Assert.False(File.Exists(marker));
        Assert.Contains("dotnet", result.Command, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AppliesWorkingDirectoryEnvironmentOverridesAndStandardInput()
    {
        var factory = CreateFactory();
        var token = TestContext.Current.CancellationToken;
        using var workspace = new TempWorkspace();
        var basePending = factory.Path(workspace.Root).Forever();
        Assert.Null(basePending.TimeoutDuration);
        Assert.Null(basePending.IdleTimeoutDuration);

        var pwdCommand = OperatingSystem.IsWindows() ? "cd" : "pwd";
        var dirResult = await basePending.RunAsync(pwdCommand, cancellationToken: token);
        Assert.True(dirResult.Successful);
        Assert.Contains(workspace.Name, dirResult.Output, StringComparison.Ordinal);

        var envCommand = OperatingSystem.IsWindows()
            ? "echo \"%LARASHARP_PROC_TEST%|%LARASHARP_REMOVED%\""
            : "printf '%s|%s' \"$LARASHARP_PROC_TEST\" \"$LARASHARP_REMOVED\"";
        var envPending = basePending
            .Env(new Dictionary<string, string?> { ["LARASHARP_PROC_TEST"] = "present", ["LARASHARP_REMOVED"] = "initial" })
            .Env(new Dictionary<string, string?> { ["LARASHARP_REMOVED"] = null });
        Assert.Empty(basePending.Environment);

        var envResult = await envPending.RunAsync(envCommand, cancellationToken: token);
        Assert.True(envResult.Successful);
        Assert.Contains("present|", envResult.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("initial", envResult.Output, StringComparison.Ordinal);

        var echoStdin = OperatingSystem.IsWindows() ? "findstr \"^\"" : "cat";
        var inputResult = await factory.Input("hello-from-stdin\n").RunAsync(echoStdin, cancellationToken: token);
        Assert.True(inputResult.Successful);
        Assert.True(inputResult.SeeInOutput("hello-from-stdin"));
        Assert.False(inputResult.Output.StartsWith('\uFEFF', StringComparison.Ordinal));
    }

    [Fact]
    public async Task HandlesNonZeroExitCodesStderrAndThrowHelpers()
    {
        var factory = CreateFactory();
        var token = TestContext.Current.CancellationToken;
        var failCommand = OperatingSystem.IsWindows()
            ? "echo boom-stderr 1>&2 & exit /b 7"
            : "echo boom-stderr >&2; exit 7";

        var result = await factory.RunAsync(failCommand, cancellationToken: token);
        Assert.False(result.Successful);
        Assert.True(result.Failed);
        Assert.Equal(7, result.ExitCode);
        Assert.True(result.SeeInErrorOutput("boom-stderr"));
        Assert.Same(result, result.ThrowIf(false));

        var ex = Assert.Throws<ProcessFailedException>(() => result.Throw());
        Assert.Same(result, ex.Result);
        Assert.Contains("7", ex.Message, StringComparison.Ordinal);
        Assert.Contains("boom-stderr", ex.Message, StringComparison.Ordinal);

        Assert.Throws<ProcessFailedException>(() => result.ThrowIf(true));

        var silentFailure = new ProcessResult("false", 1, "", "");
        var silentEx = new ProcessFailedException(silentFailure);
        Assert.Contains("exit code 1", silentEx.Message, StringComparison.Ordinal);
        Assert.Equal("The external process failed.", new ProcessFailedException().Message);
        Assert.Equal("custom", new ProcessFailedException("custom").Message);
        Assert.NotNull(new ProcessFailedException("wrap", new InvalidOperationException()).InnerException);
    }

    [Fact]
    public async Task SupportsAsyncStartWaitLatestOutputWaitUntilAndStop()
    {
        var factory = CreateFactory();
        var token = TestContext.Current.CancellationToken;
        var longCommand = OperatingSystem.IsWindows()
            ? "echo READY & echo WARN 1>&2 & ping -n 31 127.0.0.1 >nul"
            : "printf 'READY\\n'; printf 'WARN\\n' >&2; sleep 30";

        var invoked = factory.Start(longCommand);
        try
        {
            Assert.NotNull(invoked.Id);
            Assert.True(invoked.Id > 0);

            var ready = await invoked.WaitUntilAsync(
                (type, data) => type == ProcessOutputType.Out && data.Contains("READY", StringComparison.Ordinal),
                token);
            Assert.True(ready.Successful);
            Assert.True(invoked.Running);
            Assert.Contains("READY", invoked.Output(), StringComparison.Ordinal);

            var firstChunk = invoked.LatestOutput();
            Assert.Contains("READY", firstChunk, StringComparison.Ordinal);
            Assert.Equal("", invoked.LatestOutput());

            var alreadyBuffered = await invoked.WaitUntilAsync(
                (type, data) => type == ProcessOutputType.Out && data.Contains("READY", StringComparison.Ordinal),
                CancellationToken.None);
            Assert.Contains("READY", alreadyBuffered.Output, StringComparison.Ordinal);

            var stderrBuffered = await invoked.WaitUntilAsync(
                (type, data) => type == ProcessOutputType.Err && data.Contains("WARN", StringComparison.Ordinal),
                token);
            Assert.Contains("WARN", stderrBuffered.ErrorOutput, StringComparison.Ordinal);

            invoked.Stop();
            var finalResult = await invoked.WaitAsync(token);
            invoked.Stop();
            Assert.False(invoked.Running);
            Assert.Contains("READY", finalResult.Output, StringComparison.Ordinal);
            Assert.Contains("WARN", invoked.ErrorOutput(), StringComparison.Ordinal);
            Assert.Contains("WARN", invoked.LatestErrorOutput(), StringComparison.Ordinal);
            Assert.Equal("", invoked.LatestErrorOutput());

            var afterExitWait = await invoked.WaitUntilAsync((_, _) => false, token);
            Assert.Equal(finalResult.ExitCode, afterExitWait.ExitCode);
        }
        finally
        {
            (invoked as IDisposable)?.Dispose();
            (invoked as IDisposable)?.Dispose();
        }

        var fast = factory.Start("dotnet", ["--version"]);
        var exitedBeforeMatch = await fast.WaitUntilAsync((_, data) => data.Contains("NEVER_MATCHES", StringComparison.Ordinal), token);
        Assert.True(exitedBeforeMatch.Successful);
        Assert.False(fast.Running);
    }

    [Fact]
    public async Task EnforcesExecutionTimeoutIdleTimeoutAndCancellation()
    {
        var factory = CreateFactory();
        var token = TestContext.Current.CancellationToken;
        var sleepCommand = OperatingSystem.IsWindows()
            ? "ping -n 31 127.0.0.1 >nul"
            : "sleep 30";

        var timedOut = await Assert.ThrowsAsync<ProcessTimedOutException>(() =>
            factory.Timeout(TimeSpan.FromMilliseconds(200)).RunAsync(sleepCommand, cancellationToken: token));
        Assert.False(timedOut.IsIdleTimeout);
        Assert.Equal(sleepCommand, timedOut.Command);
        Assert.Equal(TimeSpan.FromMilliseconds(200), timedOut.Timeout);
        Assert.NotNull(timedOut.Result);
        Assert.Contains("exceeded the timeout", timedOut.Message, StringComparison.Ordinal);

        var tickThenSleep = OperatingSystem.IsWindows()
            ? "echo tick & ping -n 31 127.0.0.1 >nul"
            : "printf 'tick\\n'; sleep 30";

        var idleTimedOut = await Assert.ThrowsAsync<ProcessTimedOutException>(() =>
            factory.Timeout(TimeSpan.FromSeconds(30))
                .IdleTimeout(TimeSpan.FromMilliseconds(250))
                .RunAsync(tickThenSleep, cancellationToken: token));
        Assert.True(idleTimedOut.IsIdleTimeout);
        Assert.Contains("idle timeout", idleTimedOut.Message, StringComparison.Ordinal);
        Assert.NotNull(idleTimedOut.Result);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            factory.Timeout(TimeSpan.FromSeconds(30)).RunAsync(sleepCommand, cancellationToken: cts.Token));

        using var alreadyCancelled = new CancellationTokenSource();
        await alreadyCancelled.CancelAsync();
        var started = factory.Start(sleepCommand);
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => started.WaitAsync(alreadyCancelled.Token));
        }
        finally
        {
            (started as IDisposable)?.Dispose();
        }

        Assert.Throws<Win32Exception>(() => factory.Start("larasharp-nonexistent-binary-99999", []));
        Assert.Equal("The external process timed out.", new ProcessTimedOutException().Message);
        Assert.Equal("timeout", new ProcessTimedOutException("timeout").Message);
        Assert.NotNull(new ProcessTimedOutException("wrap", new InvalidOperationException()).InnerException);
    }

    [Fact]
    public async Task WaitUntilHandlesPredicateExceptionsCrossChunkMatchesAndCancelledWaiters()
    {
        var buffer = new ProcessOutputBuffer(callback: null, quiet: false);
        var throwingWaiter = buffer.RegisterWaiter((_, _) => throw new InvalidOperationException("predicate boom"));
        var crossChunkWaiter = buffer.RegisterWaiter((type, data) => type == ProcessOutputType.Out && data.Contains("READY", StringComparison.Ordinal));
        var cancelledCalls = 0;
        var cancelledWaiter = buffer.RegisterWaiter((_, _) =>
        {
            Interlocked.Increment(ref cancelledCalls);
            return false;
        });

        buffer.UnregisterWaiter(cancelledWaiter);
        buffer.Append(ProcessOutputType.Out, "REA");
        await Assert.ThrowsAsync<InvalidOperationException>(() => throwingWaiter);
        Assert.False(crossChunkWaiter.IsCompleted);

        buffer.Append(ProcessOutputType.Out, "DY\nMORE");
        Assert.True(await crossChunkWaiter.ConfigureAwait(true));
        Assert.Equal("READY\nMORE", buffer.GetOutput());
        Assert.Equal(0, Volatile.Read(ref cancelledCalls));

        var factory = CreateFactory();
        var token = TestContext.Current.CancellationToken;
        var splitCommand = OperatingSystem.IsWindows()
            ? "powershell -NoProfile -Command \"[Console]::Out.Write('REA'); [Console]::Out.Flush(); Start-Sleep -Milliseconds 100; [Console]::Out.WriteLine('DY'); [Console]::Out.WriteLine('TAIL')\""
            : "printf 'REA'; sleep 0.1; printf 'DY\\nTAIL\\n'";

        var started = factory.Start(splitCommand);
        var matched = await started.WaitUntilAsync((_, data) => data.Contains("READY", StringComparison.Ordinal), token);
        Assert.Contains("READY", matched.Output, StringComparison.Ordinal);
        var completed = await started.WaitAsync(token);
        Assert.True(completed.Successful);
        Assert.Contains("TAIL", completed.Output, StringComparison.Ordinal);

        var sleeper = OperatingSystem.IsWindows() ? "ping -n 31 127.0.0.1 >nul" : "sleep 30";
        var running = factory.Start(sleeper);
        using var cancelWait = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            running.WaitUntilAsync((_, _) => false, cancelWait.Token));
        ((IDisposable)running).Dispose();
        var disposedResult = await running.WaitAsync(token);
        Assert.False(running.Running);
        Assert.NotNull(disposedResult);
    }

    [Fact]
    public async Task ValidatesConfigurationGuardsAndExecutableExtraction()
    {
        var factory = CreateFactory();
        Assert.Throws<ArgumentNullException>(() => new ProcessFactory(null!));
        Assert.Null(factory.Forever().TimeoutDuration);
        var pending = factory.NewPendingProcess();
        Assert.Equal(PendingProcess.DefaultTimeout, pending.TimeoutDuration);
        Assert.Equal("", pending.DisplayCommand);

        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<InvalidOperationException>(() => pending.RunAsync(cancellationToken: token));
        Assert.Throws<InvalidOperationException>(() => pending.Start());
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Timeout(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.IdleTimeout(TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentException>(() => factory.WithArguments("dotnet", ["ok", null!]));

        var quoted = factory.WithArguments("/usr/local/bin/my tool", "hello world", "", "a\"b");
        Assert.Equal("\"/usr/local/bin/my tool\" \"hello world\" \"\" \"a\\\"b\"", quoted.DisplayCommand);
        Assert.Equal("my tool", ProcessStartInfoBuilder.ExtractExecutableName(quoted));
        Assert.Equal("dotnet", ProcessStartInfoBuilder.ExtractExecutableName(factory.NewPendingProcess().Command("SECRET_KEY=topsecret /usr/bin/dotnet --version")));
        Assert.Equal("my tool", ProcessStartInfoBuilder.ExtractExecutableName(factory.NewPendingProcess().Command("\"/opt/my tool\" --arg")));
        Assert.Equal("foo-bar=1", ProcessStartInfoBuilder.ExtractExecutableName(factory.NewPendingProcess().Command("  foo-bar=1 --flag")));
        Assert.Equal("unknown", ProcessStartInfoBuilder.ExtractExecutableName(factory.NewPendingProcess()));
        Assert.Equal("unknown", ProcessStartInfoBuilder.ExtractExecutableName(factory.NewPendingProcess().Command("ONLY_VAR=1")));
        Assert.Equal("unknown", ProcessStartInfoBuilder.ExtractExecutableName(factory.WithArguments("/")));

        var windowsStartInfo = ProcessStartInfoBuilder.Build(
            factory.NewPendingProcess().Command("findstr /i \"hello\""), isWindows: true);
        Assert.Empty(windowsStartInfo.ArgumentList);
        Assert.Equal("/d /s /c \"findstr /i \"hello\"\"", windowsStartInfo.Arguments);

        var unixStartInfo = ProcessStartInfoBuilder.Build(
            factory.NewPendingProcess().Command("printf 'hi'"), isWindows: false);
        Assert.Equal("/bin/sh", unixStartInfo.FileName);
        Assert.Equal(["-c", "printf 'hi'"], unixStartInfo.ArgumentList);
    }
}
