using Larasharp.Framework.Process;
using Larasharp.Framework.Process.Contracts;
using Larasharp.Framework.Testing;
using Xunit;

namespace Larasharp.Tests.Unit.Process;

public sealed class ProcessFakeTests
{
    [Fact]
    public async Task StubsWithWildcardsHandlersSequencesAndAssertions()
    {
        var token = TestContext.Current.CancellationToken;
        var fake = new ProcessFake()
            .Fake("git status*", ProcessFake.Result(output: "clean\n"))
            .Fake("echo *", pending => ProcessFake.Result(output: $"input:{pending.StandardInput ?? ""}"))
            .FakeSequence("deploy *",
                ProcessFake.Result(errorOutput: "transient", exitCode: 1),
                ProcessFake.Result(output: "deployed"))
            .PreventStrayProcesses();

        fake.AssertNothingRan();
        var factory = fake.CreateFactory();

        var gitOutput = new List<(ProcessOutputType Type, string Data)>();
        var status = await factory.RunAsync("git status --short", (type, data) => gitOutput.Add((type, data)), token);
        Assert.True(status.Successful);
        Assert.Equal("git status --short", status.Command);
        Assert.Equal("clean\n", status.Output);
        Assert.Single(gitOutput);

        var quietOutput = new List<string>();
        var echoed = await factory.Quietly().Input("payload").RunAsync("echo hi", (_, data) => quietOutput.Add(data), token);
        Assert.Equal("input:payload", echoed.Output);
        Assert.Empty(quietOutput);

        var firstDeploy = await factory.RunAsync("deploy prod", cancellationToken: token);
        Assert.True(firstDeploy.Failed);
        Assert.Equal(1, firstDeploy.ExitCode);
        Assert.Equal("transient", firstDeploy.ErrorOutput);

        var secondDeploy = await factory.RunAsync("deploy prod", cancellationToken: token);
        Assert.True(secondDeploy.Successful);
        Assert.Equal("deployed", secondDeploy.Output);

        await Assert.ThrowsAsync<InvalidOperationException>(() => factory.RunAsync("deploy prod", cancellationToken: token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => factory.RunAsync("rm -rf /", cancellationToken: token));

        fake.AssertRan("git status*");
        fake.AssertRan((pending, result) => pending.StandardInput == "payload" && result.SeeInOutput("input:payload"));
        fake.AssertRanTimes("deploy *", 2);
        fake.AssertNotRan("npm *");
        Assert.Equal(4, fake.Recorded.Count);

        Assert.Throws<InvalidOperationException>(() => fake.AssertRan("npm *"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertRan((_, result) => result.ExitCode == 99));
        Assert.Throws<InvalidOperationException>(() => fake.AssertRanTimes("deploy *", 1));
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotRan("git *"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertNothingRan());
        Assert.Throws<ArgumentException>(() => fake.FakeSequence("x*"));
    }

    [Fact]
    public async Task SupportsStartPipesPoolsDefaultFallbackAndDiRegistration()
    {
        var token = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        new ProcessServiceProvider().Register(services);

        var fake = ProcessFake.Register(services)
            .Fake("step-1", ProcessFake.Result(output: "raw-data", errorOutput: "note"))
            .Fake("step-2", pending => ProcessFake.Result(output: pending.StandardInput!.ToUpperInvariant()))
            .Fake("explicit", new ProcessResult("explicit-cmd", 0, "ok", ""));

        await using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IProcessFactory>();
        Assert.Same(fake, provider.GetRequiredService<IProcessRunner>());

        var explicitResult = await factory.RunAsync("explicit", cancellationToken: token);
        Assert.Equal("explicit-cmd", explicitResult.Command);

        var fallback = await factory.RunAsync("unmatched-command", cancellationToken: token);
        Assert.True(fallback.Successful);
        Assert.Equal("", fallback.Output);
        Assert.Equal("unmatched-command", fallback.Command);

        var piped = await factory.PipeAsync(pipe =>
        {
            pipe.Command("step-1");
            pipe.Command("step-2");
        }, cancellationToken: token);
        Assert.Equal("RAW-DATA", piped.Output);

        var poolResults = await factory.ConcurrentlyAsync(pool =>
        {
            pool.As("a").Command("step-1");
            pool.As("b").Command("unmatched-pool");
        }, cancellationToken: token);
        Assert.True(poolResults.Successful);
        Assert.Equal("raw-data", poolResults["a"].Output);

        var streamedErr = new List<string>();
        var started = factory.Start("step-1", (type, data) =>
        {
            if (type == ProcessOutputType.Err)
                streamedErr.Add(data);
        });
        Assert.NotNull(started.Id);
        Assert.True(started.Running);
        Assert.Equal("raw-data", started.Output());
        Assert.Equal("note", started.ErrorOutput());
        Assert.Equal("raw-data", started.LatestOutput());
        Assert.Equal("", started.LatestOutput());
        Assert.Equal("note", started.LatestErrorOutput());
        Assert.Equal("", started.LatestErrorOutput());
        Assert.Single(streamedErr);

        var matched = await started.WaitUntilAsync((type, data) => type == ProcessOutputType.Out && data.Contains("raw", StringComparison.Ordinal), token);
        Assert.Equal("raw-data", matched.Output);
        Assert.True(started.Running);

        var matchedErr = await started.WaitUntilAsync((type, data) => type == ProcessOutputType.Err && data.Contains("note", StringComparison.Ordinal), token);
        Assert.Equal("note", matchedErr.ErrorOutput);
        Assert.True(started.Running);

        var waited = await started.WaitAsync(token);
        Assert.Equal("raw-data", waited.Output);
        Assert.False(started.Running);

        var startedToStop = factory.Start("step-1");
        startedToStop.Stop();
        Assert.False(startedToStop.Running);

        var unmatchedWait = factory.Start("step-1");
        await unmatchedWait.WaitUntilAsync((_, _) => false, token);
        Assert.False(unmatchedWait.Running);
    }
}
