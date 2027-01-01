using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerFixture")]
public sealed class ShardEndToEndTests
{
    [Fact]
    public async Task ShardsUnionCoversEveryClassOncePreservesExplicitCollectionsAndSupportsEmptyShards()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            RunnerFixtureHarness.WriteProject(tempDir);
            var logPath = Path.Combine(tempDir, "executed.log");
            WriteShardingFixture(tempDir, logPath, collectionPerAssembly: false);

            var build = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "build", "-v", "q");
            Assert.Equal(0, build.ExitCode);

            // Dry-run prints plan and executes nothing.
            var dryRun = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "run", "--no-build", "--", "--shard", "1/3", "--dry-run");
            Assert.Equal(0, dryRun.ExitCode);
            Assert.Contains("Larasharp shard 1/3:", dryRun.Output, StringComparison.Ordinal);
            Assert.False(File.Exists(logPath));

            // Run shards 1/3, 2/3, 3/3 and record which classes ran in which shard.
            var shardByClass = new Dictionary<string, int>(StringComparer.Ordinal);
            var allRuns = new List<string>();
            for (var shard = 1; shard <= 3; shard++)
            {
                if (File.Exists(logPath))
                    File.Delete(logPath);

                var run = await RunnerFixtureHarness.RunDotnetAsync(
                    tempDir, "run", "--no-build", "--", "--shard", string.Create(CultureInfo.InvariantCulture, $"{shard}/3"));
                Assert.Equal(0, run.ExitCode);

                var lines = File.Exists(logPath)
                    ? await File.ReadAllLinesAsync(logPath, TestContext.Current.CancellationToken)
                    : [];
                foreach (var entry in lines)
                {
                    allRuns.Add(entry);
                    shardByClass[entry] = shard;
                }
            }

            string[] expectedTests =
            [
                "NamedA.Runs",
                "NamedB.Runs",
                "TypedA.Runs",
                "GenericB.Runs",
                "Solo1.Runs",
                "Solo2.Runs",
                "Solo3.Runs",
            ];
            Assert.Equal(expectedTests.Length, allRuns.Count);
            Assert.Equal(expectedTests.OrderBy(static x => x, StringComparer.Ordinal), allRuns.OrderBy(static x => x, StringComparer.Ordinal));

            // Explicit string collection and Type/Generic collection must each stay in a single shard.
            Assert.Equal(shardByClass["NamedA.Runs"], shardByClass["NamedB.Runs"]);
            Assert.Equal(shardByClass["TypedA.Runs"], shardByClass["GenericB.Runs"]);

            // Empty shard (10/10 on 5 units) skips execution and exits 0.
            if (File.Exists(logPath))
                File.Delete(logPath);
            var emptyShard = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "run", "--no-build", "--", "--shard", "10/10");
            Assert.Equal(0, emptyShard.ExitCode);
            Assert.Contains("0/5 unit(s)", emptyShard.Output, StringComparison.Ordinal);
            Assert.False(File.Exists(logPath));

            // --shard-granularity class allows splitting explicit collections across shards.
            var classDryRun = await RunnerFixtureHarness.RunDotnetAsync(
                tempDir, "run", "--no-build", "--", "--shard", "1/2", "--shard-granularity", "class", "--tia-explain");
            Assert.Equal(0, classDryRun.ExitCode);
            Assert.Contains("/7 unit(s)", classDryRun.Output, StringComparison.Ordinal);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task CollectionPerAssemblyStillShardsUnannotatedClassesPerClass()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            RunnerFixtureHarness.WriteProject(tempDir);
            var logPath = Path.Combine(tempDir, "executed.log");
            WriteShardingFixture(tempDir, logPath, collectionPerAssembly: true);

            var build = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "build", "-v", "q");
            Assert.Equal(0, build.ExitCode);

            var shard1 = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "run", "--no-build", "--", "--shard", "1/2", "--dry-run");
            var shard2 = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "run", "--no-build", "--", "--shard", "2/2", "--dry-run");
            Assert.Equal(0, shard1.ExitCode);
            Assert.Equal(0, shard2.ExitCode);
            // 2 explicit collections + 3 unannotated classes = 5 units (not collapsed to 1 assembly unit).
            Assert.Contains("/5 unit(s)", shard1.Output, StringComparison.Ordinal);
            Assert.Contains("/5 unit(s)", shard2.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("0/5 unit(s)", shard1.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("0/5 unit(s)", shard2.Output, StringComparison.Ordinal);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    private static void WriteShardingFixture(string directory, string logPath, bool collectionPerAssembly)
    {
        var behavior = collectionPerAssembly
            ? "\n[assembly: CollectionBehavior(CollectionBehavior.CollectionPerAssembly)]\n"
            : string.Empty;
        var escapedPath = logPath.Replace("\\", "\\\\", StringComparison.Ordinal);

        File.WriteAllText(
            Path.Combine(directory, "ShardingTests.cs"),
            $$"""
            using System.IO;
            using Xunit;
            {{behavior}}
            public sealed class SharedFixture;

            [CollectionDefinition]
            public sealed class TypedGroup : ICollectionFixture<SharedFixture>;

            internal static class TestLog
            {
                private static readonly object Gate = new();
                public static void Record(string name)
                {
                    lock (Gate)
                        File.AppendAllText("{{escapedPath}}", name + "\n");
                }
            }

            [Collection("Named")]
            public sealed class NamedA { [Fact] public void Runs() => TestLog.Record("NamedA.Runs"); }

            [Collection("Named")]
            public sealed class NamedB { [Fact] public void Runs() => TestLog.Record("NamedB.Runs"); }

            [Collection(typeof(TypedGroup))]
            public sealed class TypedA { [Fact] public void Runs() => TestLog.Record("TypedA.Runs"); }

            [Collection<TypedGroup>]
            public sealed class GenericB { [Fact] public void Runs() => TestLog.Record("GenericB.Runs"); }

            public sealed class Solo1 { [Fact] public void Runs() => TestLog.Record("Solo1.Runs"); }
            public sealed class Solo2 { [Fact] public void Runs() => TestLog.Record("Solo2.Runs"); }
            public sealed class Solo3 { [Fact] public void Runs() => TestLog.Record("Solo3.Runs"); }
            """);
    }
}
