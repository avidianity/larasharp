using System.Text.Json;
using Larasharp.Framework.Testing.Runner;
using Larasharp.Framework.Testing.Runner.Cli;
using Larasharp.Framework.Testing.Runner.Timings;
using Larasharp.Framework.Testing.Runner.Xunit;
using Xunit;
using Xunit.Sdk;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerSession")]
public sealed class TimingExportTests
{
    [Fact]
    public void ResolvesRepoRelativePosixPathsAndSafeMultiProjectTargets()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(tempDir, ".git"));
            var nested = Path.Combine(tempDir, "tests", "Unit", "App.Tests.Unit.csproj");
            Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
            File.WriteAllText(nested, "<Project />");

            var relative = ProjectIdentityResolver.ToRepoRelativePosixPath(nested);
            Assert.Equal("tests/Unit/App.Tests.Unit.csproj", relative);
            Assert.Equal("Larasharp.Tests.Unit", ProjectIdentityResolver.ResolveProjectKey(typeof(TimingExportTests).Assembly));

            var solutionDir = RunnerFixtureHarness.CreateTempDirectory();
            try
            {
                File.WriteAllText(Path.Combine(solutionDir, "App.slnx"), "<Solution />");
                var proj = Path.Combine(solutionDir, "tests", "My.Tests.csproj");
                Directory.CreateDirectory(Path.GetDirectoryName(proj)!);
                File.WriteAllText(proj, "<Project />");
                Assert.Equal("tests/My.Tests.csproj", ProjectIdentityResolver.ToRepoRelativePosixPath(proj));
            }
            finally
            {
                RunnerFixtureHarness.TryDeleteDirectory(solutionDir);
            }

            Assert.Null(ProjectIdentityResolver.FindRepositoryRoot(null));
            Assert.Equal("Standalone.csproj", ProjectIdentityResolver.ToRepoRelativePosixPath("/Standalone.csproj"));
            Assert.Equal("project", TimingPathResolver.SanitizeSlug("   "));
            Assert.Equal("My_Proj.Tests", TimingPathResolver.SanitizeSlug("My Proj.Tests"));

            var outDir = Path.Combine(tempDir, "out");
            Directory.CreateDirectory(outDir);
            var unitPath = TimingPathResolver.ResolveOutputPath(outDir, "tests/Unit/App.Unit.csproj", new ShardSpec(1, 4));
            var featurePath = TimingPathResolver.ResolveOutputPath(outDir, "tests/Feature/App.Feature.csproj", new ShardSpec(1, 4));
            Assert.NotEqual(unitPath, featurePath);
            Assert.EndsWith("App.Unit.shard-1-of-4.timings.json", unitPath, StringComparison.Ordinal);
            Assert.EndsWith("App.Feature.shard-1-of-4.timings.json", featurePath, StringComparison.Ordinal);

            var unsharded = TimingPathResolver.ResolveOutputPath(Path.Combine(tempDir, "newdir") + "/", "tests/Unit/App.Unit.csproj", null);
            Assert.EndsWith("App.Unit.timings.json", unsharded, StringComparison.Ordinal);

            var templated = TimingPathResolver.ResolveOutputPath(
                Path.Combine(outDir, "{project}-{shard}.json"), "tests/Unit/App.Unit.csproj", new ShardSpec(2, 3));
            Assert.EndsWith("App.Unit-shard-2-of-3.json", templated, StringComparison.Ordinal);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task RecorderSeparatesSingleClassAndMultiClassCollectionsAndFlagsFailuresAndPartials()
    {
        var framework = new ImpactTestFramework();
        await using var scope = framework.ConfigureAwait(false);
        var discovered = await RunnerFixtureHarness.DiscoverAsync(
            framework,
            typeof(ShardSpecTests),
            typeof(RunnerOptionsTests),
            typeof(RunnerAutoWiringTests),
            typeof(ShardEndToEndTests));

        // Select only 1 test case from ShardSpecTests (partial) and all from the rest.
        var shardSpecCases = discovered.Where(static tc => tc.TestClass.Class == typeof(ShardSpecTests)).ToArray();
        var selected = discovered.Where(static tc => tc.TestClass.Class != typeof(ShardSpecTests))
            .Append(shardSpecCases[0])
            .ToArray();

        var recorder = new ExecutionRecorderSink(RunnerFixtureHarness.NullSink(), discovered, selected);

        // Single-class collection with failure.
        recorder.OnMessage(new FakeCollectionStarting("col-1"));
        recorder.OnMessage(new FakeClassStarting("cls-1", "col-1", typeof(ShardSpecTests).FullName!));
        recorder.OnMessage(new FakeClassCleanupFailure("cls-1"));
        recorder.OnMessage(new FakeClassFinished("cls-1", 0.05m, testsTotal: 1, testsFailed: 0, testsNotRun: 0));
        recorder.OnMessage(new FakeCollectionFinished("col-1", 0.12m, testsFailed: 0));

        // Multi-class explicit collection with overhead and collection cleanup failure.
        recorder.OnMessage(new FakeCollectionStarting("col-2"));
        recorder.OnMessage(new FakeClassStarting("cls-2a", "col-2", typeof(RunnerAutoWiringTests).FullName!));
        recorder.OnMessage(new FakeClassFinished("cls-2a", 0.02m, testsTotal: 2, testsFailed: 0, testsNotRun: 0));
        recorder.OnMessage(new FakeClassStarting("cls-2b", "col-2", typeof(ShardEndToEndTests).FullName!));
        recorder.OnMessage(new FakeClassFinished("cls-2b", 0.03m, testsTotal: 2, testsFailed: 1, testsNotRun: 0));
        recorder.OnMessage(new FakeCollectionCleanupFailure("col-2"));
        recorder.OnMessage(new FakeCollectionFinished("col-2", 0.25m, testsFailed: 1));

        // Orphan class outside collection still records; unknown IDs are ignored safely.
        recorder.OnMessage(new FakeClassStarting("cls-3", "missing-col", typeof(RunnerOptionsTests).FullName!));
        recorder.OnMessage(new FakeClassFinished("cls-3", 0.04m, testsTotal: 3, testsFailed: 0, testsNotRun: 0));
        recorder.OnMessage(new FakeClassFinished("unknown-cls", 0.01m, testsTotal: 1, testsFailed: 0, testsNotRun: 0));
        recorder.OnMessage(new FakeCollectionFinished("unknown-col", 0.01m, testsFailed: 0));

        var unshardedObs = recorder.BuildObservation("tests/Unit/App.Tests.csproj", null, completeSelection: true);
        Assert.Null(unshardedObs.Shard);
        Assert.Null(unshardedObs.ShardIndex);
        Assert.Null(unshardedObs.ShardCount);

        var observation = recorder.BuildObservation("tests/Unit/App.Tests.csproj", new ShardSpec(1, 2), completeSelection: true);

        Assert.Equal(TimingObservationFile.CurrentSchema, observation.Schema);
        Assert.Equal("1/2", observation.Shard);
        Assert.Equal(1, observation.ShardIndex);
        Assert.Equal(2, observation.ShardCount);
        Assert.True(observation.CompleteSelection);

        var partialClass = Assert.Single(observation.Classes, item => item.ClassName == typeof(ShardSpecTests).FullName);
        Assert.True(partialClass.Partial);
        Assert.True(partialClass.Failed);
        Assert.True(partialClass.DurationMs >= 120);

        var fullClass = Assert.Single(observation.Classes, item => item.ClassName == typeof(RunnerOptionsTests).FullName);
        Assert.False(fullClass.Partial);
        Assert.False(fullClass.Failed);

        var overhead = Assert.Single(observation.CollectionOverheads, static item => item.CollectionName == "RunnerFixture");
        Assert.Equal(2, overhead.ClassCount);
        Assert.True(overhead.Failed);
        Assert.True(overhead.OverheadMs >= 150);

        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            var file = Path.Combine(tempDir, "timings.json");
            ExecutionRecorderSink.WriteAtomic(file, observation);
            var raw = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
            var roundTrip = JsonSerializer.Deserialize(raw, TimingJsonContext.Default.TimingObservationFile);
            Assert.NotNull(roundTrip);
            Assert.Equal(observation.Classes.Count, roundTrip.Classes.Count);

            // Empty shard executed via ImpactTestFrameworkExecutor also writes a valid empty observation file.
            var executor = Assert.IsType<ImpactTestFrameworkExecutor>(framework.GetExecutor(typeof(TimingExportTests).Assembly));
            var emptyOut = Path.Combine(tempDir, "empty.json");
            await RunnerFixtureHarness.RunWithOptionsAsync(
                executor,
                discovered,
                new Dictionary<string, string[]> { ["shard"] = ["10/10"], ["timings-out"] = [emptyOut] });

            Assert.True(File.Exists(emptyOut));
            var emptyObs = JsonSerializer.Deserialize(
                await File.ReadAllTextAsync(emptyOut, TestContext.Current.CancellationToken),
                TimingJsonContext.Default.TimingObservationFile);
            Assert.NotNull(emptyObs);
            Assert.Empty(emptyObs.Classes);
            Assert.Empty(emptyObs.CollectionOverheads);
            Assert.Equal("10/10", emptyObs.Shard);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    private sealed class FakeCollectionStarting(string id) : ITestCollectionStarting
    {
        public string AssemblyUniqueID => "asm";
        public string TestCollectionUniqueID => id;
        public string UniqueID => id;
        public string TestCollectionDisplayName => id;
        public string? TestCollectionClassName => null;
        public DateTimeOffset StartTime => DateTimeOffset.UtcNow;
        public IReadOnlyDictionary<string, IReadOnlyCollection<string>> Traits => new Dictionary<string, IReadOnlyCollection<string>>();
        public string ToJson() => "{}";
    }

    private sealed class FakeCollectionFinished(string id, decimal time, int testsFailed) : ITestCollectionFinished
    {
        public string AssemblyUniqueID => "asm";
        public string TestCollectionUniqueID => id;
        public decimal ExecutionTime => time;
        public DateTimeOffset FinishTime => DateTimeOffset.UtcNow;
        public int TestsFailed => testsFailed;
        public int TestsNotRun => 0;
        public int TestsSkipped => 0;
        public int TestsTotal => 2;
        public string ToJson() => "{}";
    }

    private sealed class FakeCollectionCleanupFailure(string id) : ITestCollectionCleanupFailure
    {
        public string AssemblyUniqueID => "asm";
        public string TestCollectionUniqueID => id;
        public int[] ExceptionParentIndices => [-1];
        public string?[] ExceptionTypes => ["System.Exception"];
        public string[] Messages => ["cleanup failed"];
        public string?[] StackTraces => [null];
        public string ToJson() => "{}";
    }

    private sealed class FakeClassStarting(string id, string collectionId, string className) : ITestClassStarting
    {
        public string AssemblyUniqueID => "asm";
        public string TestCollectionUniqueID => collectionId;
        public string TestClassUniqueID => id;
        public string UniqueID => id;
        public string TestClassName => className;
        public string? TestClassNamespace => null;
        public string TestClassSimpleName => className;
        public DateTimeOffset StartTime => DateTimeOffset.UtcNow;
        public IReadOnlyDictionary<string, IReadOnlyCollection<string>> Traits => new Dictionary<string, IReadOnlyCollection<string>>();
        public string ToJson() => "{}";
    }

    private sealed class FakeClassFinished(string id, decimal time, int testsTotal, int testsFailed, int testsNotRun) : ITestClassFinished
    {
        public string AssemblyUniqueID => "asm";
        public string TestCollectionUniqueID => "col";
        public string? TestClassUniqueID => id;
        public decimal ExecutionTime => time;
        public DateTimeOffset FinishTime => DateTimeOffset.UtcNow;
        public int TestsFailed => testsFailed;
        public int TestsNotRun => testsNotRun;
        public int TestsSkipped => 0;
        public int TestsTotal => testsTotal;
        public string ToJson() => "{}";
    }

    private sealed class FakeClassCleanupFailure(string id) : ITestClassCleanupFailure
    {
        public string AssemblyUniqueID => "asm";
        public string TestCollectionUniqueID => "col";
        public string? TestClassUniqueID => id;
        public int[] ExceptionParentIndices => [-1];
        public string?[] ExceptionTypes => ["System.Exception"];
        public string[] Messages => ["class cleanup failed"];
        public string?[] StackTraces => [null];
        public string ToJson() => "{}";
    }
}
