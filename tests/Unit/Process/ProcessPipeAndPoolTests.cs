using System.Collections.Concurrent;
using Larasharp.Framework.Process;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Process;

public sealed class ProcessPipeAndPoolTests
{
    private static ProcessFactory CreateFactory() => new(new SystemProcessRunner());

    [Fact]
    public async Task PipeChainsStdoutToNextStdinAndShortCircuitsOnFailure()
    {
        var factory = CreateFactory();
        var token = TestContext.Current.CancellationToken;
        var streamed = new ConcurrentQueue<string>();

        var step1 = OperatingSystem.IsWindows() ? "echo hello pipeline" : "printf 'hello pipeline\\n'";
        var step2 = OperatingSystem.IsWindows() ? "findstr /i \"hello\"" : "tr a-z A-Z";

        var piped = await factory.PipeAsync(pipe =>
        {
            pipe.Command(step1);
            pipe.Add(step => step.Timeout(TimeSpan.FromSeconds(10)).Command(step2));
        }, (_, data) => streamed.Enqueue(data), token);

        Assert.True(piped.Successful);
        Assert.Contains(OperatingSystem.IsWindows() ? "hello pipeline" : "HELLO PIPELINE", piped.Output, StringComparison.Ordinal);
        Assert.NotEmpty(streamed);

        var failStep = OperatingSystem.IsWindows() ? "echo fail-first 1>&2 & exit /b 5" : "echo fail-first >&2; exit 5";
        var secondExecuted = false;
        var failedPipe = await factory.PipeAsync(pipe =>
        {
            pipe.Add(factory.NewPendingProcess().Command(failStep));
            pipe.WithArguments("dotnet", "--version");
        }, (_, data) =>
        {
            if (data.Contains('.', StringComparison.Ordinal))
                secondExecuted = true;
        }, token);

        Assert.True(failedPipe.Failed);
        Assert.Equal(5, failedPipe.ExitCode);
        Assert.True(failedPipe.SeeInErrorOutput("fail-first"));
        Assert.False(secondExecuted);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            factory.PipeAsync(_ => { }, cancellationToken: token));
    }

    [Fact]
    public async Task ConcurrentlyRunsNamedAndIndexedProcessesAndTagsOutput()
    {
        var factory = CreateFactory();
        var token = TestContext.Current.CancellationToken;
        var outputKeys = new ConcurrentBag<string>();
        using var workspace = new TempWorkspace();

        var results = await factory.ConcurrentlyAsync(pool =>
        {
            pool.As("version")
                .Path(workspace.Root)
                .Env(new Dictionary<string, string?> { ["LARASHARP_POOL"] = "1" })
                .Timeout(TimeSpan.FromSeconds(15))
                .IdleTimeout(TimeSpan.FromSeconds(10))
                .WithArguments("dotnet", "--version");
            pool.As("second")
                .Forever()
                .Quietly()
                .Input("")
                .Command("dotnet --version");
            pool.WithArguments("dotnet", "--version");
            pool.Command("dotnet --version");
            pool.Add(factory.WithArguments("dotnet", "--version"));
            pool.Add("configured", step => step.Quietly().WithArguments("dotnet", "--version"));
            pool.Add("direct", factory.WithArguments("dotnet", "--version"));
            pool.Add(step => step.WithArguments("dotnet", "--version"));
        }, (_, _, key) => outputKeys.Add(key), token);

        Assert.True(results.Successful);
        Assert.False(results.Failed);
        Assert.Equal(8, results.Count);
        Assert.Equal(8, results.All.Count);
        Assert.True(results.ContainsKey("version"));
        Assert.False(results.ContainsKey("missing"));
        Assert.Equal(results["version"].Output, results[0].Output);
        Assert.Equal(results["second"].Output, results[1].Output);
        Assert.Contains("version", outputKeys);
        Assert.DoesNotContain("second", outputKeys);
        Assert.DoesNotContain("configured", outputKeys);

        var empty = await factory.ConcurrentlyAsync(_ => { }, cancellationToken: token);
        Assert.True(empty.Successful);
        Assert.Empty(empty.All);

        await Assert.ThrowsAsync<ArgumentException>(() => factory.ConcurrentlyAsync(pool =>
        {
            pool.As("dup").WithArguments("dotnet", "--version");
            pool.As("dup").WithArguments("dotnet", "--version");
        }, cancellationToken: token));
    }
}
