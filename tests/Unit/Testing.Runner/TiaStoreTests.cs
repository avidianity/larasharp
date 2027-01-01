using Larasharp.Framework.Testing.Runner.Tia;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

public sealed class TiaStoreTests
{
    [Fact]
    public void BitsetRoundTripsUnionsIntersectsAndHandlesEdgeCases()
    {
        ulong[] bits = [];
        bits = TiaBitset.SetBit(bits, -1);
        Assert.Empty(bits);
        Assert.False(TiaBitset.HasBit(bits, -1));
        Assert.False(TiaBitset.HasBit(bits, 0));

        bits = TiaBitset.SetBit(bits, 0);
        bits = TiaBitset.SetBit(bits, 63);
        bits = TiaBitset.SetBit(bits, 130);
        Assert.True(TiaBitset.HasBit(bits, 0));
        Assert.True(TiaBitset.HasBit(bits, 63));
        Assert.True(TiaBitset.HasBit(bits, 130));
        Assert.False(TiaBitset.HasBit(bits, 64));

        var bytes = TiaBitset.ToBytes(bits);
        var restored = TiaBitset.FromBytes(bytes);
        Assert.Equal([0, 63, 130], TiaBitset.EnumerateSetBits(restored));

        Assert.Empty(TiaBitset.ToBytes([0UL, 0UL]));
        Assert.Empty(TiaBitset.FromBytes([1, 2, 3]));
        Assert.Empty(TiaBitset.FromBytes(new byte[8]));
        Assert.Equal([0], TiaBitset.EnumerateSetBits(TiaBitset.FromBytes([1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0])));
        Assert.Empty(TiaBitset.Union([], []));

        var other = TiaBitset.SetBit([], 64);
        Assert.False(TiaBitset.Intersects(restored, other));
        var merged = TiaBitset.Union(restored, other);
        Assert.True(TiaBitset.Intersects(merged, other));
        Assert.Equal([0, 63, 64, 130], TiaBitset.EnumerateSetBits(merged));
    }

    [Fact]
    public void SqliteStoreCommitsAtomicallyRebuildsInvertedDependentsAndResetsCleanly()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            var store = new TiaStore(tempDir);
            Assert.False(store.Exists);
            Assert.Empty(store.LoadSnapshot().FilesByPath);

            int fileA = 0;
            int fileB = 0;
            store.Commit(writer =>
            {
                writer.SetMetadata("git_head", "abc123");
                writer.SetMetadata("env_fingerprint", "fp1");
                fileA = writer.UpsertFile("app/A.cs", "HASH_A", 10, 100);
                fileB = writer.UpsertFile("app/B.cs", "HASH_B", 20, 200);
                var touched = TiaBitset.SetBit(TiaBitset.SetBit([], fileA), fileB);
                writer.UpsertTest("uid-1", "TestOne", "SuiteA", TiaTestOutcome.Passed, touched, alwaysRun: false);
                writer.UpsertTest("uid-2", "TestTwo", "SuiteB", TiaTestOutcome.Failed, TiaBitset.SetBit([], fileB), alwaysRun: true);
                writer.ReplaceCctorEdges(fileA, [fileB]);
                writer.ReplaceStaticEdgesForSource(fileB, [fileA]);
            });

            Assert.True(store.Exists);
            var snapshot = store.LoadSnapshot();
            Assert.Equal("abc123", snapshot.GitHead);
            Assert.Equal("fp1", snapshot.EnvironmentFingerprint);
            Assert.Equal(2, snapshot.FilesByPath.Count);
            Assert.Equal(2, snapshot.TestsByUniqueId.Count);
            Assert.Equal(TiaTestOutcome.Failed, snapshot.TestsByUniqueId["uid-2"].LastOutcome);
            Assert.True(snapshot.TestsByUniqueId["uid-2"].AlwaysRun);
            Assert.Single(TiaBitset.EnumerateSetBits(snapshot.FileDependents[fileA]));
            Assert.Equal(2, TiaBitset.EnumerateSetBits(snapshot.FileDependents[fileB]).Count);
            Assert.Equal([fileB], snapshot.CctorEdges[fileA]);
            Assert.Equal([fileA], snapshot.StaticEdges[fileB]);

            // Failed transaction rolls back atomically leaving prior index untouched.
            Assert.Throws<InvalidOperationException>(() =>
                store.Commit(writer =>
                {
                    writer.DeleteTests(["uid-1"]);
                    writer.DeleteFile("app/A.cs");
                    throw new InvalidOperationException("simulated crash");
                }));

            var afterCrash = store.LoadSnapshot();
            Assert.Equal(2, afterCrash.FilesByPath.Count);
            Assert.Equal(2, afterCrash.TestsByUniqueId.Count);

            // Commit deletion of file and test.
            store.Commit(writer =>
            {
                writer.DeleteTests(["uid-2"]);
                writer.DeleteFile("app/B.cs");
            });

            var afterDelete = store.LoadSnapshot();
            Assert.Single(afterDelete.FilesByPath);
            Assert.Single(afterDelete.TestsByUniqueId);

            // Schema version mismatch returns empty snapshot safely.
            store.Commit(writer => writer.SetMetadata("schema_version", "999"), rebuildDependents: false);
            Assert.Empty(store.LoadSnapshot().FilesByPath);

            // Reset removes db, wal/shm, and .bin hit-maps cleanly.
            File.WriteAllBytes(Path.Combine(store.DirectoryPath, "run-1.bin"), [1, 2, 3]);
            store.Reset();
            Assert.False(store.Exists);
            Assert.Empty(Directory.EnumerateFiles(store.DirectoryPath, "*.bin"));
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task LockFileBlocksConcurrentHoldersUntilReleased()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            var lockPath = Path.Combine(tempDir, ".larasharp", "tia", "tia.lock");
            var first = TiaLockFile.Acquire(lockPath);
            var acquiredSecond = false;
            var waiter = Task.Run(
                () =>
                {
                    using var second = TiaLockFile.Acquire(lockPath, TimeSpan.FromSeconds(5));
                    acquiredSecond = true;
                },
                TestContext.Current.CancellationToken);

            await Task.Delay(40, TestContext.Current.CancellationToken);
            Assert.False(acquiredSecond);
            first.Dispose();
            await waiter.WaitAsync(TestContext.Current.CancellationToken);
            Assert.True(acquiredSecond);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void EnvironmentFingerprintTracksConfigAndRelevantVariablesOnly()
    {
        var baseEnv = new Dictionary<string, string?>
        {
            ["APP_ENV"] = "testing",
            ["DB_CONNECTION"] = "sqlite",
            ["LARASHARP_CUSTOM"] = "1",
            ["TESTING_NULL"] = null,
            ["UNRELATED_VAR"] = "a",
        };
        var sameMeaningEnv = new Dictionary<string, string?>(baseEnv)
        {
            ["UNRELATED_VAR"] = "b",
        };
        var driftedEnv = new Dictionary<string, string?>(baseEnv)
        {
            ["DB_CONNECTION"] = "pgsql",
        };

        var fp1 = TiaEnvironmentFingerprint.Compute("Debug", baseEnv);
        var fp2 = TiaEnvironmentFingerprint.Compute("Debug", sameMeaningEnv);
        var fp3 = TiaEnvironmentFingerprint.Compute("Debug", driftedEnv);
        var fp4 = TiaEnvironmentFingerprint.Compute("Release", baseEnv);

        Assert.Equal(fp1, fp2);
        Assert.NotEqual(fp1, fp3);
        Assert.NotEqual(fp1, fp4);
        Assert.NotEmpty(TiaEnvironmentFingerprint.Compute("Debug"));
    }
}
