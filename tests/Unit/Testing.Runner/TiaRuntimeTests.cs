using Larasharp.Framework.Testing.Runner;
using Larasharp.Framework.Testing.Runner.Tasks;
using Larasharp.Framework.Testing.Runner.Tia;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerSession")]
public sealed class TiaRuntimeTests
{
    [Fact]
    [TiaAlwaysRun]
    public void ScopeRecordsHitsWithZeroPerHitAllocationAndGrowsBeyondInitialCapacity()
    {
        using var scope = new TiaScope(initialWords: 1);
        scope.RecordHit(-1);
        scope.RecordHit(0);
        scope.RecordHit(5);
        scope.RecordHit(200);

        // Warm hit on an already-set bit must allocate zero bytes.
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            scope.RecordHit(5);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);

        Assert.Equal([0, 5, 200], TiaBitset.EnumerateSetBits(scope.Snapshot()));
        scope.Dispose();
        scope.RecordHit(10);
        Assert.Empty(scope.Snapshot());
    }

    [Fact]
    public void FileTableNormalizesPersistsAndLoadsSubsets()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            var table = new TiaFileTable();
            var idA = table.GetOrAssign(@"app\Billing.cs");
            var idB = table.GetOrAssign("/app/Shipping.cs");
            Assert.Equal(idA, table.GetOrAssign("app/Billing.cs"));
            Assert.NotEqual(idA, idB);
            Assert.True(table.TryGetPath(idA, out var pathA));
            Assert.Equal("app/Billing.cs", pathA);
            Assert.True(table.TryGetId("app/Shipping.cs", out var foundB));
            Assert.Equal(idB, foundB);

            var mapPath = TiaFileTable.MapFilePath(tempDir);
            table.SaveToFile(mapPath);

            var outDir = Path.Combine(tempDir, "out");
            Directory.CreateDirectory(outDir);
            TiaFileTable.SaveSubset(Path.Combine(outDir, "Extra.tia.map"), [(10, "app/Extra.cs")]);

            var loaded = TiaFileTable.LoadForRepository(tempDir, outDir);
            Assert.Equal("app/Billing.cs", loaded.IdToPath[idA]);
            Assert.Equal("app/Shipping.cs", loaded.IdToPath[idB]);
            Assert.Equal("app/Extra.cs", loaded.IdToPath[10]);
            Assert.Equal(3, loaded.PathToId.Count);
            loaded.Register(0, "ignored");
            Assert.NotEmpty(TiaFileTable.CanonicalizePath(Path.Combine(tempDir, "missing", "nested", "file.cs")));
            Assert.True(Path.EndsInDirectorySeparator(TiaFileTable.EnsureTrailingSeparator(tempDir)));
            Assert.True(Path.EndsInDirectorySeparator(TiaFileTable.EnsureTrailingSeparator(tempDir + Path.DirectorySeparatorChar)));
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task RuntimeIsolatesConcurrentScopesTracksCctorClosureAndMapsCopiedFiles()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            var outDir = Path.Combine(tempDir, "out");
            Directory.CreateDirectory(Path.Combine(tempDir, "database", "queries"));
            Directory.CreateDirectory(Path.Combine(outDir, "database", "queries"));
            var repoSql = Path.Combine(tempDir, "database", "queries", "find.sql");
            var outSql = Path.Combine(outDir, "database", "queries", "find.sql");
            await File.WriteAllTextAsync(repoSql, "SELECT 1;", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(outSql, "SELECT 1;", TestContext.Current.CancellationToken);

            using var runtime = TiaRuntime.BeginSession(tempDir, outDir);
            Assert.True(TiaRuntime.IsActive);
            Assert.Same(runtime, TiaRuntime.Current);

            var scopeA = runtime.GetOrCreateTestScope("test-a");
            var scopeB = runtime.GetOrCreateTestScope("test-b");

            var taskA = Task.Run(
                async () =>
                {
                    using var _ = TiaRuntime.PushExplicitScope(scopeA);
                    TiaProbe.Hit(101);
                    await Task.Yield();
                    TiaProbe.EnterCctor(10);
                    TiaProbe.EnterCctor(11);
                    TiaProbe.Hit(12);
                    TiaProbe.LeaveCctor();
                    TiaProbe.LeaveCctor();
                    TiaProbe.RecordFileRead(outSql);
                },
                TestContext.Current.CancellationToken);

            var taskB = Task.Run(
                async () =>
                {
                    using var _ = TiaRuntime.PushExplicitScope(scopeB);
                    TiaProbe.Hit(102);
                    await Task.Yield();
                    TiaProbe.RecordFileRead(repoSql);
                },
                TestContext.Current.CancellationToken);

            await Task.WhenAll(taskA, taskB);

            // Detached thread without active test scope records into global unattributed bits.
            var detachedDone = new TaskCompletionSource();
            using (ExecutionContext.SuppressFlow())
            {
                var thread = new Thread(() =>
                {
                    TiaProbe.Hit(99);
                    detachedDone.SetResult();
                });
                thread.Start();
            }

            await detachedDone.Task.WaitAsync(TestContext.Current.CancellationToken);

            Assert.Contains(99, TiaBitset.EnumerateSetBits(runtime.SnapshotGlobalUnattributed()));

            var bitsA = runtime.SnapshotCombinedTestBits("test-a", null, null);
            var bitsB = runtime.SnapshotCombinedTestBits("test-b", null, null);
            Assert.True(TiaBitset.HasBit(bitsA, 101));
            Assert.False(TiaBitset.HasBit(bitsA, 102));
            Assert.True(TiaBitset.HasBit(bitsA, 99));
            Assert.True(TiaBitset.HasBit(bitsB, 102));
            Assert.False(TiaBitset.HasBit(bitsB, 101));
            Assert.True(TiaBitset.HasBit(bitsB, 99));

            var closure = runtime.SnapshotCctorClosure();
            Assert.Equal([11, 12], closure[10]);
            Assert.Equal([12], closure[11]);

            var mapped = runtime.SnapshotFileTable();
            Assert.Contains("database/queries/find.sql", mapped.Values);
            Assert.Null(runtime.TryMapToRepoRelative(""));
            Assert.Null(runtime.TryMapToRepoRelative(Path.Combine(outDir, "missing.sql")));
            Assert.Null(runtime.TryMapToRepoRelative(Path.GetTempPath()));

            // Direct ambient TestContext.Current hit, fixture scopes, and defensive edge cases.
            runtime.GetOrCreateClassFixtureScope("cls-1").RecordHit(50);
            runtime.GetOrCreateCollectionFixtureScope("col-1").RecordHit(51);
            var combinedWithFixtures = runtime.SnapshotCombinedTestBits("test-a", "cls-1", "col-1");
            Assert.True(TiaBitset.HasBit(combinedWithFixtures, 50));
            Assert.True(TiaBitset.HasBit(combinedWithFixtures, 51));
            TiaProbe.Hit(77);
            TiaProbe.Hit(-1);
            TiaProbe.EnterCctor(-1);
            TiaProbe.EnterCctor(10);
            TiaProbe.Hit(10);
            TiaProbe.LeaveCctor();
            TiaProbe.LeaveCctor();
            TiaProbe.RecordFileRead("");
            TiaProbe.RecordFileRead(Path.Combine(outDir, "missing.sql"));
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void HitMapArtifactRoundTripsIngestsMergesFailedHitMapsAndPrunesDeletedTests()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(tempDir, "app"));
            File.WriteAllText(Path.Combine(tempDir, "app", "A.cs"), "class A {}");
            File.WriteAllText(Path.Combine(tempDir, "app", "B.cs"), "class B {}");

            var store = new TiaStore(tempDir);
            var fileMap = new Dictionary<int, string> { [1] = "app/A.cs", [2] = "app/B.cs" };
            var cctor = new Dictionary<int, IReadOnlyList<int>> { [1] = [2] };

            var initial = new TiaHitMapRecord(
                fileMap,
                GlobalUnattributedBits: [],
                cctor,
                [
                    new TiaRecordedTest("uid-1", "Test1", "Suite", TiaTestOutcome.Passed, false, TiaBitset.SetBit([], 1)),
                    new TiaRecordedTest("uid-2", "Test2", "Suite", TiaTestOutcome.Passed, false, TiaBitset.SetBit([], 2)),
                ]);

            var binPath = TiaHitMapArtifact.WriteAtomic(store.DirectoryPath, initial);
            var roundTrip = TiaHitMapArtifact.Read(binPath);
            Assert.Equal(2, roundTrip.Tests.Count);
            Assert.Equal([2], roundTrip.CctorClosure[1]);

            Assert.Equal(1, TiaHitMapArtifact.IngestPending(tempDir, store, "head1", "fp1"));
            Assert.False(File.Exists(binPath));

            // Failing run touching only file 2 must union with prior file 1 so early throws never drop dependencies.
            var failedRun = new TiaHitMapRecord(
                fileMap,
                GlobalUnattributedBits: [],
                new Dictionary<int, IReadOnlyList<int>>(),
                [
                    new TiaRecordedTest("uid-1", "Test1", "Suite", TiaTestOutcome.Failed, false, TiaBitset.SetBit([], 2)),
                ]);
            TiaHitMapArtifact.WriteAtomic(store.DirectoryPath, failedRun);
            Assert.Equal(1, TiaHitMapArtifact.IngestPending(tempDir, store, "head2", "fp1", new HashSet<string>(["uid-1"], StringComparer.Ordinal)));

            var snapshot = store.LoadSnapshot();
            Assert.Single(snapshot.TestsByUniqueId);
            var test1 = snapshot.TestsByUniqueId["uid-1"];
            Assert.Equal(TiaTestOutcome.Failed, test1.LastOutcome);
            var fileAId = snapshot.FilesByPath["app/A.cs"].Id;
            var fileBId = snapshot.FilesByPath["app/B.cs"].Id;
            Assert.True(TiaBitset.HasBit(test1.TouchedFiles, fileAId));
            Assert.True(TiaBitset.HasBit(test1.TouchedFiles, fileBId));

            // Invalid artifact throws InvalidDataException.
            var badPath = Path.Combine(store.DirectoryPath, "bad.bin");
            File.WriteAllBytes(badPath, [0, 1, 2, 3, 4, 5, 6, 7]);
            Assert.Throws<InvalidDataException>(() => TiaHitMapArtifact.Read(badPath));
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void WeaverHandlesEmptyOutsideTargetAndCorruptAssembliesGracefully()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            var targetDir = Path.Combine(tempDir, "out");
            Directory.CreateDirectory(targetDir);
            var badDll = Path.Combine(targetDir, "Corrupt.dll");
            File.WriteAllText(badDll, "not-a-pe");
            File.WriteAllText(Path.ChangeExtension(badDll, ".pdb"), "not-a-pdb");

            var messages = new List<string>();
            var warnings = new List<string>();
            TiaWeaveBatch.WeavePaths(
                targetDir,
                tempDir,
                [
                    "",
                    badDll,
                    Path.Combine(tempDir, "outside.dll"),
                    Path.Combine(targetDir, "Missing.dll"),
                    Path.Combine(targetDir, "Larasharp.Testing.Runner.dll"),
                ],
                messages.Add,
                warnings.Add);

            Assert.Empty(messages);

            // Inactive probe calls are safe no-ops.
            TiaProbe.Hit(1);
            TiaProbe.EnterCctor(1);
            TiaProbe.LeaveCctor();
            TiaProbe.RecordFileRead("app/A.cs");
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task ExecutionSinkCapturesOutcomesAlwaysRunAndBuildsHitMapRecord()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            var framework = new ImpactTestFramework();
            await using var scope = framework.ConfigureAwait(false);
            var discovered = await RunnerFixtureHarness.DiscoverAsync(framework, typeof(TiaRuntimeTests));
            Assert.True(discovered.Count >= 3);

            using var runtime = TiaRuntime.BeginSession(tempDir);
            var sink = new TiaExecutionSink(RunnerFixtureHarness.NullSink(), discovered);

            var passedCase = Assert.Single(discovered, static tc => tc.TestCaseDisplayName.Contains(nameof(ScopeRecordsHitsWithZeroPerHitAllocationAndGrowsBeyondInitialCapacity), StringComparison.Ordinal));
            var failedCase = Assert.Single(discovered, static tc => tc.TestCaseDisplayName.Contains(nameof(FileTableNormalizesPersistsAndLoadsSubsets), StringComparison.Ordinal));
            var skippedCase = Assert.Single(discovered, static tc => tc.TestCaseDisplayName.Contains(nameof(WeaverHandlesEmptyOutsideTargetAndCorruptAssembliesGracefully), StringComparison.Ordinal));

            using (TiaRuntime.PushExplicitScope(runtime.GetOrCreateTestScope(passedCase.UniqueID)))
                TiaProbe.Hit(5);

            sink.OnMessage(CreatePassed(passedCase, "t1"));
            sink.OnMessage(CreateFailed(failedCase, "t2", "boom"));
            sink.OnMessage(new Xunit.v3.TestSkipped
            {
                AssemblyUniqueID = "asm",
                ExecutionTime = 0m,
                FinishTime = DateTimeOffset.UtcNow,
                Output = string.Empty,
                Reason = "skip",
                TestCaseUniqueID = skippedCase.UniqueID,
                TestClassUniqueID = skippedCase.TestClass.UniqueID,
                TestCollectionUniqueID = skippedCase.TestCollection.UniqueID,
                TestMethodUniqueID = skippedCase.TestMethod.UniqueID,
                TestUniqueID = "t3",
                Warnings = null,
            });

            var record = sink.BuildRecord(runtime);
            Assert.Equal(3, record.Tests.Count);
            var recordedPass = Assert.Single(record.Tests, t => t.UniqueId == passedCase.UniqueID);
            Assert.Equal(TiaTestOutcome.Passed, recordedPass.Outcome);
            Assert.True(recordedPass.AlwaysRun);
            Assert.True(TiaBitset.HasBit(recordedPass.TouchedFileBits, 5));

            var recordedFail = Assert.Single(record.Tests, t => t.UniqueId == failedCase.UniqueID);
            Assert.Equal(TiaTestOutcome.Failed, recordedFail.Outcome);
            Assert.False(recordedFail.AlwaysRun);

            // Duplicate outcomes preserve Failed precedence (Passed -> Failed and Failed -> Passed).
            sink.OnMessage(CreatePassed(failedCase, "t2b"));
            sink.OnMessage(CreatePassed(passedCase, "t1b"));
            sink.OnMessage(CreateFailed(skippedCase, "t3b", "late"));

            var recordedSkip = Assert.Single(record.Tests, t => t.UniqueId == skippedCase.UniqueID);
            Assert.Equal(TiaTestOutcome.Skipped, recordedSkip.Outcome);

            // Empty sink flush is a no-op; populated sink flushes cleanly.
            var executor = (Larasharp.Framework.Testing.Runner.Xunit.ImpactTestFrameworkExecutor)framework.GetExecutor(typeof(TiaRuntimeTests).Assembly);
            var defaultOpts = Larasharp.Framework.Testing.Runner.Cli.RunnerOptions.From(new FakeCommandLineOptions([]));
            executor.FlushTiaHitMap(tempDir, runtime, new TiaExecutionSink(RunnerFixtureHarness.NullSink(), discovered), discovered, canPruneAssembly: false, defaultOpts);

            // Unknown UID fallback + FlushTiaHitMap integration.
            sink.OnMessage(new Xunit.v3.TestPassed
            {
                AssemblyUniqueID = "asm",
                ExecutionTime = 0m,
                FinishTime = DateTimeOffset.UtcNow,
                Output = string.Empty,
                TestCaseUniqueID = "unknown-uid",
                TestClassUniqueID = "unknown-cls",
                TestCollectionUniqueID = "unknown-col",
                TestMethodUniqueID = "unknown-m",
                TestUniqueID = "t4",
                Warnings = null,
            });
            executor.FlushTiaHitMap(tempDir, runtime, sink, discovered, canPruneAssembly: true, defaultOpts);
            Assert.True(new TiaStore(tempDir).Exists);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    private static Xunit.v3.TestPassed CreatePassed(Xunit.v3.IXunitTestCase testCase, string testUid) =>
        new()
        {
            AssemblyUniqueID = "asm",
            ExecutionTime = 0.01m,
            FinishTime = DateTimeOffset.UtcNow,
            Output = string.Empty,
            TestCaseUniqueID = testCase.UniqueID,
            TestClassUniqueID = testCase.TestClass.UniqueID,
            TestCollectionUniqueID = testCase.TestCollection.UniqueID,
            TestMethodUniqueID = testCase.TestMethod.UniqueID,
            TestUniqueID = testUid,
            Warnings = null,
        };

    private static Xunit.v3.TestFailed CreateFailed(Xunit.v3.IXunitTestCase testCase, string testUid, string message) =>
        new()
        {
            AssemblyUniqueID = "asm",
            Cause = Xunit.Sdk.FailureCause.Assertion,
            ExceptionParentIndices = [-1],
            ExceptionTypes = ["System.Exception"],
            ExecutionTime = 0.01m,
            FinishTime = DateTimeOffset.UtcNow,
            Messages = [message],
            Output = string.Empty,
            StackTraces = [""],
            TestCaseUniqueID = testCase.UniqueID,
            TestClassUniqueID = testCase.TestClass.UniqueID,
            TestCollectionUniqueID = testCase.TestCollection.UniqueID,
            TestMethodUniqueID = testCase.TestMethod.UniqueID,
            TestUniqueID = testUid,
            Warnings = null,
        };
}
