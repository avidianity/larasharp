using System.Text.Json;
using Larasharp.Framework.Testing.Runner.Timings;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerFixture")]
public sealed class TimingExportEndToEndTests
{
    [Fact]
    public async Task ExportsClassAndCollectionOverheadObservationsIncludingFailedAndEmptyShards()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(tempDir, ".git"));
            var projectDir = Path.Combine(tempDir, "tests", "Demo");
            Directory.CreateDirectory(projectDir);
            RunnerFixtureHarness.WriteProject(projectDir);
            WriteTimingFixture(projectDir);

            var build = await RunnerFixtureHarness.RunDotnetAsync(projectDir, "build", "-v", "q");
            Assert.Equal(0, build.ExitCode);

            var timingsDir = Path.Combine(tempDir, "timings");
            var run = await RunnerFixtureHarness.RunDotnetAsync(
                projectDir, "run", "--no-build", "--", "--timings-out", timingsDir);
            // One class intentionally fails, so exit code is 2, yet timing file must still be written.
            Assert.Equal(2, run.ExitCode);

            var written = Path.Combine(timingsDir, "Fixture.Tests.timings.json");
            Assert.True(File.Exists(written));
            var observation = JsonSerializer.Deserialize(
                await File.ReadAllTextAsync(written, TestContext.Current.CancellationToken),
                TimingJsonContext.Default.TimingObservationFile);
            Assert.NotNull(observation);
            Assert.Equal("tests/Demo/Fixture.Tests.csproj", observation.Project);
            Assert.Null(observation.Shard);
            Assert.True(observation.CompleteSelection);

            var solo = Assert.Single(observation.Classes, static item => item.ClassName == "SoloSlowClass");
            Assert.False(solo.Failed);
            Assert.False(solo.Partial);
            Assert.True(solo.DurationMs >= 40);

            var failing = Assert.Single(observation.Classes, static item => item.ClassName == "FailingClass");
            Assert.True(failing.Failed);

            var overhead = Assert.Single(observation.CollectionOverheads, static item => item.CollectionName == "SlowShared");
            Assert.Equal(2, overhead.ClassCount);
            Assert.True(overhead.OverheadMs >= 30);

            // Empty shard writes valid empty observation JSON and exits 0.
            var emptyOut = Path.Combine(timingsDir, "empty-shard.json");
            var emptyRun = await RunnerFixtureHarness.RunDotnetAsync(
                projectDir, "run", "--no-build", "--", "--shard", "10/10", "--timings-out", emptyOut);
            Assert.Equal(0, emptyRun.ExitCode);
            Assert.True(File.Exists(emptyOut));
            var emptyObs = JsonSerializer.Deserialize(
                await File.ReadAllTextAsync(emptyOut, TestContext.Current.CancellationToken),
                TimingJsonContext.Default.TimingObservationFile);
            Assert.NotNull(emptyObs);
            Assert.Equal("10/10", emptyObs.Shard);
            Assert.Empty(emptyObs.Classes);
            Assert.Empty(emptyObs.CollectionOverheads);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    private static void WriteTimingFixture(string directory)
    {
        File.WriteAllText(
            Path.Combine(directory, "TimingFixtureTests.cs"),
            """
            using Xunit;

            public sealed class SlowCollectionFixture : IAsyncLifetime
            {
                public async ValueTask InitializeAsync() => await Task.Delay(60);
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            public sealed class SlowClassFixture : IAsyncLifetime
            {
                public async ValueTask InitializeAsync() => await Task.Delay(50);
                public ValueTask DisposeAsync() => ValueTask.CompletedTask;
            }

            [CollectionDefinition("SlowShared")]
            public sealed class SlowSharedDefinition : ICollectionFixture<SlowCollectionFixture>;

            [Collection("SlowShared")]
            public sealed class SharedA { [Fact] public void Runs() => Assert.True(true); }

            [Collection("SlowShared")]
            public sealed class SharedB { [Fact] public void Runs() => Assert.True(true); }

            public sealed class SoloSlowClass(SlowClassFixture _) : IClassFixture<SlowClassFixture>
            {
                [Fact]
                public void Runs() => Assert.True(true);
            }

            public sealed class FailingClass
            {
                [Fact]
                public void Boom() => Assert.Fail("expected failure");
            }
            """);
    }
}
