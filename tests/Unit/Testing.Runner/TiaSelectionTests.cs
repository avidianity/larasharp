using Larasharp.Framework.Testing.Runner;
using Larasharp.Framework.Testing.Runner.Cli;
using Larasharp.Framework.Testing.Runner.Tia;
using Larasharp.Framework.Testing.Runner.Xunit;
using Xunit;
using Xunit.Sdk;
using Xunit.v3;

namespace Larasharp.Tests.Unit.Testing.Runner;

public sealed class TiaSelectionTests
{
    [Fact]
    public void CiGuardBlocksAffectedInCiUnlessExplicitlyAllowed()
    {
        Assert.True(CiGuard.Validate(affected: false, allowCi: false, _ => "true").IsAllowed);
        Assert.True(CiGuard.Validate(affected: true, allowCi: true, _ => "true").IsAllowed);
        Assert.True(CiGuard.Validate(affected: true, allowCi: false, _ => null).IsAllowed);
        Assert.True(CiGuard.Validate(affected: true, allowCi: false, _ => "false").IsAllowed);
        Assert.True(CiGuard.Validate(affected: true, allowCi: false, _ => "0").IsAllowed);

        var blocked = CiGuard.Validate(affected: true, allowCi: false, name => name == "GITHUB_ACTIONS" ? "true" : null);
        Assert.False(blocked.IsAllowed);
        Assert.Contains("GITHUB_ACTIONS", blocked.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("--tia-allow-ci", blocked.ErrorMessage!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SelectorClassifiesBaselineNoCacheInvalidationTransitiveEdgesFailedSkippedAndAlwaysRun()
    {
        var framework = new ImpactTestFramework();
        await using var frameworkScope = framework.ConfigureAwait(false);
        var cases = await RunnerFixtureHarness.DiscoverAsync(framework, typeof(SelectionSampleSuite), typeof(AlwaysRunSelectionSuite));
        var passCase = Assert.Single(cases, static c => c.TestMethodName == nameof(SelectionSampleSuite.PassingOne));
        var failCase = Assert.Single(cases, static c => c.TestMethodName == nameof(SelectionSampleSuite.PreviouslyFailed));
        var skipCase = Assert.Single(cases, static c => c.TestMethodName == nameof(SelectionSampleSuite.SkippedOne));
        var uncachedCase = Assert.Single(cases, static c => c.TestMethodName == nameof(SelectionSampleSuite.UncachedOne));
        var unknownCase = Assert.Single(cases, static c => c.TestMethodName == nameof(SelectionSampleSuite.UnknownOutcome));
        var alwaysRunCase = Assert.Single(cases, static c => c.TestMethodName == nameof(AlwaysRunSelectionSuite.AlwaysRuns));

        var affectedOpts = RunnerOptions.From(new FakeCommandLineOptions(new Dictionary<string, string[]> { ["affected"] = [] }));
        var noCacheOpts = RunnerOptions.From(new FakeCommandLineOptions(new Dictionary<string, string[]> { ["affected"] = [], ["no-cache"] = [] }));
        var noChanges = EmptyChangeSet();

        // Empty baseline -> full run.
        var coldPlan = TiaSelector.Select(cases, TiaStoreSnapshot.Empty, noChanges, affectedOpts);
        Assert.True(coldPlan.IsFullRun);
        Assert.Equal(cases.Count, coldPlan.LiveTests.Count);
        Assert.Empty(coldPlan.ReplayedOutcomes);

        // Build snapshot with files 1 (A), 2 (B), 3 (C), cctor edge A->B, static edge C->A.
        var filesByPath = new Dictionary<string, TiaFileRecord>(StringComparer.Ordinal)
        {
            ["app/A.cs"] = new(1, "app/A.cs", "HA", 10, 1),
            ["app/B.cs"] = new(2, "app/B.cs", "HB", 10, 1),
            ["app/C.cs"] = new(3, "app/C.cs", "HC", 10, 1),
        };
        var filesById = filesByPath.Values.ToDictionary(static f => f.Id);
        var testsByUid = new Dictionary<string, TiaTestRecord>(StringComparer.Ordinal)
        {
            [passCase.UniqueID] = new(1, passCase.UniqueID, passCase.TestCaseDisplayName, nameof(SelectionSampleSuite), TiaTestOutcome.Passed, TiaBitset.SetBit([], 1), false),
            [failCase.UniqueID] = new(2, failCase.UniqueID, failCase.TestCaseDisplayName, nameof(SelectionSampleSuite), TiaTestOutcome.Failed, TiaBitset.SetBit([], 1), false),
            [skipCase.UniqueID] = new(3, skipCase.UniqueID, skipCase.TestCaseDisplayName, nameof(SelectionSampleSuite), TiaTestOutcome.Skipped, TiaBitset.SetBit([], 2), false),
            [unknownCase.UniqueID] = new(4, unknownCase.UniqueID, unknownCase.TestCaseDisplayName, nameof(SelectionSampleSuite), TiaTestOutcome.Unknown, [], false),
            [alwaysRunCase.UniqueID] = new(5, alwaysRunCase.UniqueID, alwaysRunCase.TestCaseDisplayName, nameof(AlwaysRunSelectionSuite), TiaTestOutcome.Passed, [], true),
        };
        var snapshot = new TiaStoreSnapshot(
            new Dictionary<string, string>(StringComparer.Ordinal),
            filesByPath,
            filesById,
            testsByUid,
            new Dictionary<int, ulong[]>(),
            new Dictionary<int, IReadOnlyList<int>> { [1] = [2] },
            new Dictionary<int, IReadOnlyList<int>> { [3] = [1] });

        // --no-cache forces all live.
        var noCachePlan = TiaSelector.Select(cases, snapshot, noChanges, noCacheOpts);
        Assert.True(noCachePlan.IsFullRun);
        Assert.Equal(cases.Count, noCachePlan.LiveTests.Count);

        // Full invalidation forces all live.
        var fullInvChange = noChanges with { FullInvalidation = true, FullInvalidationReason = "csproj changed" };
        var fullInvPlan = TiaSelector.Select(cases, snapshot, fullInvChange, affectedOpts);
        Assert.True(fullInvPlan.IsFullRun);
        Assert.Contains("csproj changed", fullInvPlan.FormatSummary(false)[0], StringComparison.Ordinal);

        // Zero changes: pass replays as Passed, skip replays as Skipped; failed, uncached, unknown, and [TiaAlwaysRun] run live.
        var zeroPlan = TiaSelector.Select(cases, snapshot, noChanges, affectedOpts);
        Assert.False(zeroPlan.IsFullRun);
        Assert.Equal(1, zeroPlan.ReplayedPassedCount);
        Assert.Equal(1, zeroPlan.ReplayedSkippedCount);
        Assert.Equal(2, zeroPlan.ReplayedTotalCount);
        Assert.Equal(TiaTestOutcome.Passed, zeroPlan.ReplayedOutcomes[passCase.UniqueID]);
        Assert.Equal(TiaTestOutcome.Skipped, zeroPlan.ReplayedOutcomes[skipCase.UniqueID]);
        Assert.Contains(failCase, zeroPlan.LiveTests);
        Assert.Contains(uncachedCase, zeroPlan.LiveTests);
        Assert.Contains(unknownCase, zeroPlan.LiveTests);
        Assert.Contains(alwaysRunCase, zeroPlan.LiveTests);
        var details = zeroPlan.FormatSummary(includeDetails: true);
        Assert.Contains(details, static l => l.Contains("[REPLAY(PASS)]", StringComparison.Ordinal));
        Assert.Contains(details, static l => l.Contains("[REPLAY(SKIP)]", StringComparison.Ordinal));
        Assert.Contains(details, static l => l.Contains("[RUN]", StringComparison.Ordinal));

        // Modifying B triggers reverse cctor edge (A -> B), invalidating passCase (touched A) AND skipCase (touched B).
        var bChanged = noChanges with { ModifiedFiles = ["app/B.cs"] };
        var bPlan = TiaSelector.Select(cases, snapshot, bChanged, affectedOpts);
        Assert.Contains(passCase, bPlan.LiveTests);
        Assert.Contains(skipCase, bPlan.LiveTests);
        Assert.Empty(bPlan.ReplayedOutcomes);

        // Modifying C triggers forward static edge (C -> A), invalidating passCase (touched A) while skipCase (touched B) still replays!
        var cChanged = noChanges with { ModifiedFiles = ["app/C.cs"] };
        var cPlan = TiaSelector.Select(cases, snapshot, cChanged, affectedOpts);
        Assert.Contains(passCase, cPlan.LiveTests);
        Assert.Equal(TiaTestOutcome.Skipped, cPlan.ReplayedOutcomes[skipCase.UniqueID]);
    }

    [Fact]
    public async Task AssemblyRunnerReplaysCachedClassesWithoutConstructingFixturesAndHandlesMixedBatches()
    {
        ReplayTrackedClassFixture.ConstructionCount = 0;
        ReplayTrackedCollectionFixture.ConstructionCount = 0;
        ReplaySharedClassFixture.ConstructionCount = 0;
        ReplayMixedSuite.LiveRuns = 0;
        ReplayMixedSuite.CachedRuns = 0;

        var framework = new ImpactTestFramework();
        await using var frameworkScope = framework.ConfigureAwait(false);
        var allCases = await RunnerFixtureHarness.DiscoverAsync(
            framework,
            typeof(ReplayAllCachedSuite),
            typeof(ReplaySharedCollectionLiveSuite),
            typeof(ReplaySharedCollectionCachedSuite),
            typeof(ReplayMixedSuite));
        var assembly = allCases[0].TestCollection.TestAssembly;

        var allCachedCase = Assert.Single(allCases, static c => c.TestClassSimpleName.EndsWith(nameof(ReplayAllCachedSuite), StringComparison.Ordinal));
        var sharedCachedCase = Assert.Single(allCases, static c => c.TestClassSimpleName.EndsWith(nameof(ReplaySharedCollectionCachedSuite), StringComparison.Ordinal));
        var liveTheoryCases = allCases.Where(static c => c.TestMethodName == nameof(ReplayMixedSuite.LiveMethod)).ToArray();
        var cachedMethodCase = Assert.Single(allCases, static c => c.TestMethodName == nameof(ReplayMixedSuite.CachedMethod));
        var cachedSkippedCase = Assert.Single(allCases, static c => c.TestMethodName == nameof(ReplayMixedSuite.CachedSkippedMethod));
        var theoryCases = allCases.Where(static c => c.TestMethodName == nameof(ReplayMixedSuite.MixedTheory)).OrderBy(static c => c.TestCaseDisplayName, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, theoryCases.Length);

        var replayed = new Dictionary<string, TiaTestOutcome>(StringComparer.Ordinal)
        {
            [allCachedCase.UniqueID] = TiaTestOutcome.Passed,
            [sharedCachedCase.UniqueID] = TiaTestOutcome.Passed,
            [cachedMethodCase.UniqueID] = TiaTestOutcome.Passed,
            [cachedSkippedCase.UniqueID] = TiaTestOutcome.Skipped,
            [theoryCases[0].UniqueID] = TiaTestOutcome.Passed,
        };

        var sink = new CapturingSink();
        await ImpactTestAssemblyRunner.RunCasesAsync(
            assembly,
            allCases,
            sink,
            RunnerFixtureHarness.EmptyExecutionOptions(),
            CancellationToken.None,
            replayed);

        // All-cached collection/class and cached class inside shared collection never instantiated their class fixtures!
        Assert.Equal(0, ReplayTrackedClassFixture.ConstructionCount);
        Assert.Equal(0, ReplayTrackedCollectionFixture.ConstructionCount);
        Assert.Equal(0, ReplaySharedClassFixture.ConstructionCount);
        Assert.Equal(0, ReplayMixedSuite.CachedRuns);
        Assert.Equal(liveTheoryCases.Length + 1, ReplayMixedSuite.LiveRuns);

        // Every discovered test emitted exactly one terminal result (Passed or Skipped), with exact counts.
        Assert.Equal(allCases.Count - 1, sink.Passed.Count);
        Assert.Single(sink.Skipped);
        Assert.Empty(sink.Failed);
        Assert.Single(sink.Messages.OfType<ITestAssemblyStarting>());
        Assert.Single(sink.Messages.OfType<ITestAssemblyFinished>());

        // ClassifyBatch empty edge case.
        Assert.Equal((false, false), ImpactTestAssemblyRunner.ClassifyBatch([], replayed));

        // Exercise executor --affected --tia-explain, --tia-cache-dir, and maintenance sync paths in-process.
        var tempCache = RunnerFixtureHarness.CreateTempDirectory();
        var tempRepo = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            var executor = Assert.IsType<ImpactTestFrameworkExecutor>(framework.GetExecutor(typeof(TiaSelectionTests).Assembly));
            var explainLines = await RunnerFixtureHarness.RunWithOptionsAsync(
                executor,
                allCases,
                new Dictionary<string, string[]>
                {
                    ["affected"] = [],
                    ["tia-explain"] = [],
                    ["tia-cache-dir"] = [tempCache],
                });
            Assert.Contains(explainLines, static l => l.Contains("Larasharp TIA:", StringComparison.Ordinal));

            // Test TiaStore schema reset on version mismatch, custom cache dir, and maintenance-only IngestPending.
            var store = new TiaStore(tempRepo, tempCache);
            store.Commit(w =>
            {
                var f1 = w.UpsertFile("app/Gone.cs", "H1", 10, 1);
                w.UpsertTest("u1", "T1", "C1", TiaTestOutcome.Passed, TiaBitset.SetBit([], f1), false, "AsmA");
                w.UpsertTest("u2", "T2", "C2", TiaTestOutcome.Passed, [], false, "AsmB");
                w.SetMetadata("schema_version", "1");
            }, rebuildDependents: false);
            // Next commit resets mismatched schema v1 -> v2 cleanly.
            store.Commit(w =>
            {
                var f1 = w.UpsertFile("app/Gone.cs", "H1", 10, 1);
                w.UpsertTest("u1", "T1", "C1", TiaTestOutcome.Passed, TiaBitset.SetBit([], f1), false, "AsmA");
                w.UpsertTest("u2", "T2", "C2", TiaTestOutcome.Passed, [], false, "AsmB");
            });

            var baselineSync = new Dictionary<string, TiaFileRecord>(StringComparer.Ordinal)
            {
                ["app/Kept.cs"] = new(0, "app/Kept.cs", "H2", 12, 2),
            };
            TiaHitMapArtifact.IngestPending(
                tempRepo,
                store,
                "head123",
                "fp1",
                liveDiscoveredTestIds: new HashSet<string>(StringComparer.Ordinal),
                assemblyName: "AsmA",
                deletedFilePaths: ["app/Gone.cs"],
                baselineFilesToSync: baselineSync);

            var synced = store.LoadSnapshot();
            Assert.False(synced.FilesByPath.ContainsKey("app/Gone.cs"));
            Assert.True(synced.FilesByPath.ContainsKey("app/Kept.cs"));
            Assert.False(synced.TestsByUniqueId.ContainsKey("u1"));
            Assert.True(synced.TestsByUniqueId.ContainsKey("u2"));

            // Test TiaExecutionSink skips replayed test IDs while still forwarding messages.
            var forwarded = new CapturingSink();
            var replayedIds = new HashSet<string>(StringComparer.Ordinal) { allCachedCase.UniqueID };
            var execSink = new TiaExecutionSink(forwarded, allCases, replayedIds, "AsmA");
            execSink.OnMessage(new TestPassed
            {
                AssemblyUniqueID = "a",
                ExecutionTime = 0m,
                FinishTime = DateTimeOffset.UtcNow,
                Output = string.Empty,
                TestCaseUniqueID = allCachedCase.UniqueID,
                TestClassUniqueID = allCachedCase.TestClass.UniqueID,
                TestCollectionUniqueID = allCachedCase.TestCollection.UniqueID,
                TestMethodUniqueID = allCachedCase.TestMethod.UniqueID,
                TestUniqueID = "t-replay",
                Warnings = null,
            });
            Assert.Single(forwarded.Passed);
            using var rt = new TiaRuntime(tempRepo);
            Assert.Empty(execSink.BuildRecord(rt).Tests);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempCache);
            RunnerFixtureHarness.TryDeleteDirectory(tempRepo);
        }
    }

    private static TiaChangeSet EmptyChangeSet() =>
        new([], [], [], UsedGit: false, GitHead: null, FullInvalidation: false, FullInvalidationReason: null, new Dictionary<string, TiaFileRecord>(StringComparer.Ordinal));

    private sealed class CapturingSink : IMessageSink
    {
        internal List<IMessageSinkMessage> Messages { get; } = [];
        internal List<ITestPassed> Passed { get; } = [];
        internal List<ITestFailed> Failed { get; } = [];
        internal List<ITestSkipped> Skipped { get; } = [];

        public bool OnMessage(IMessageSinkMessage message)
        {
            lock (Messages)
            {
                Messages.Add(message);
                switch (message)
                {
                    case ITestPassed p:
                        Passed.Add(p);
                        break;
                    case ITestFailed f:
                        Failed.Add(f);
                        break;
                    case ITestSkipped s:
                        Skipped.Add(s);
                        break;
                }
            }

            return true;
        }
    }

#pragma warning disable xUnit1000, xUnit1027, CA1812 // Sample fixture types discovered explicitly via ImpactTestFramework without auto-running in the host suite.
    private sealed class SelectionSampleSuite
    {
        [Fact]
        public void PassingOne() => Assert.True(true);

        [Fact]
        public void PreviouslyFailed() => Assert.True(true);

        [Fact(Skip = "pending")]
        public void SkippedOne() => Assert.True(true);

        [Fact]
        public void UncachedOne() => Assert.True(true);

        [Fact]
        public void UnknownOutcome() => Assert.True(true);
    }

    [TiaAlwaysRun]
    private sealed class AlwaysRunSelectionSuite
    {
        [Fact]
        public void AlwaysRuns() => Assert.True(true);
    }

    private sealed class ReplayTrackedClassFixture
    {
        internal static int ConstructionCount;

        public ReplayTrackedClassFixture() => Interlocked.Increment(ref ConstructionCount);
    }

    private sealed class ReplayTrackedCollectionFixture
    {
        internal static int ConstructionCount;

        public ReplayTrackedCollectionFixture() => Interlocked.Increment(ref ConstructionCount);
    }

    [CollectionDefinition("ReplayTrackedCollection")]
    private sealed class ReplayTrackedCollectionDefinition : ICollectionFixture<ReplayTrackedCollectionFixture>;

    [Collection("ReplayTrackedCollection")]
    private sealed class ReplayAllCachedSuite(ReplayTrackedClassFixture classFixture, ReplayTrackedCollectionFixture collectionFixture)
        : IClassFixture<ReplayTrackedClassFixture>
    {
        private readonly ReplayTrackedClassFixture classFixture = classFixture;
        private readonly ReplayTrackedCollectionFixture collectionFixture = collectionFixture;

        [Fact]
        public void CachedOnlyTest()
        {
            Assert.NotNull(classFixture);
            Assert.NotNull(collectionFixture);
        }
    }

    private sealed class ReplaySharedClassFixture
    {
        internal static int ConstructionCount;

        public ReplaySharedClassFixture() => Interlocked.Increment(ref ConstructionCount);
    }

    [Collection("ReplaySharedMixedCollection")]
    private sealed class ReplaySharedCollectionLiveSuite
    {
        [Fact]
        public void SharedLiveTest() => Assert.True(true);
    }

    [Collection("ReplaySharedMixedCollection")]
    private sealed class ReplaySharedCollectionCachedSuite(ReplaySharedClassFixture fixture)
        : IClassFixture<ReplaySharedClassFixture>
    {
        private readonly ReplaySharedClassFixture fixture = fixture;

        [Fact]
        public void SharedCachedTest() => Assert.NotNull(fixture);
    }

    private sealed class ReplayMixedSuite
    {
        internal static int LiveRuns;
        internal static int CachedRuns;

        [Fact]
        public void LiveMethod() => Interlocked.Increment(ref LiveRuns);

        [Fact]
        public void CachedMethod() => Interlocked.Increment(ref CachedRuns);

        [Fact(Skip = "still skipped")]
        public void CachedSkippedMethod() => Interlocked.Increment(ref CachedRuns);

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public void MixedTheory(int value)
        {
            Assert.True(value > 0);
            Interlocked.Increment(ref LiveRuns);
        }
    }
#pragma warning restore xUnit1000, xUnit1027, CA1812
}
