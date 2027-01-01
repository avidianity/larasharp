using System.Globalization;
using System.Text.Json;
using Larasharp.Framework.Testing.Runner.Timings;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerFixture")]
public sealed class WarmStartShardingEndToEndTests
{
    [Fact]
    public async Task ExportsShardsMergesManifestAndReusesAcrossDifferentShardCounts()
    {
        using var fixture = await RunnerFixtureHarness.CreateBuiltGitProjectAsync(
            Path.Combine("tests", "Balanced"), WriteWeightedFixture);

        var obsDir = Path.Combine(fixture.RootDirectory, "shard-timings");
        for (var shard = 1; shard <= 2; shard++)
        {
            var run = await RunnerFixtureHarness.RunDotnetAsync(
                fixture.ProjectDirectory,
                "run",
                "--no-build",
                "--",
                "--shard",
                string.Create(CultureInfo.InvariantCulture, $"{shard}/2"),
                "--timings-out",
                obsDir);
            Assert.Equal(0, run.ExitCode);
        }

        var manifestPath = Path.Combine(fixture.RootDirectory, "timings-manifest.json");
        var merge = await RunnerFixtureHarness.RunDotnetAsync(
            fixture.ProjectDirectory,
                "run",
                "--no-build",
                "--",
                "--merge-timings",
                obsDir,
                "--into",
                manifestPath,
                "--ema-alpha",
                "0.4");
            Assert.Equal(0, merge.ExitCode);
            Assert.Contains("Larasharp timings merged: 2 observation file(s)", merge.Output, StringComparison.Ordinal);
            Assert.True(File.Exists(manifestPath));

            var manifest = JsonSerializer.Deserialize(
                await File.ReadAllTextAsync(manifestPath, TestContext.Current.CancellationToken),
                TimingJsonContext.Default.TimingManifest);
            Assert.NotNull(manifest);
            Assert.True(manifest.Projects["tests/Balanced/Fixture.Tests.csproj"].Classes["HeavyClass"].EmaMs >= 80);

        // Reuse 2-shard manifest immediately with 4 shards (no re-recording needed) and verify imbalance warning.
        var shardFour = await RunnerFixtureHarness.RunDotnetAsync(
            fixture.ProjectDirectory,
            "run",
            "--no-build",
            "--",
            "--shard",
            "1/4",
            "--timings-in",
            manifestPath,
            "--dry-run");
        Assert.Equal(0, shardFour.ExitCode);
        Assert.Contains("Warning: shard unit 'class:HeavyClass'", shardFour.Output, StringComparison.Ordinal);

        // Corrupt manifest warns and falls back cleanly to cold start.
        var corruptPath = Path.Combine(fixture.RootDirectory, "bad.json");
        await File.WriteAllTextAsync(corruptPath, "{broken", TestContext.Current.CancellationToken);
        var fallback = await RunnerFixtureHarness.RunDotnetAsync(
            fixture.ProjectDirectory,
            "run",
            "--no-build",
            "--",
            "--shard",
            "1/2",
            "--timings-in",
            corruptPath,
            "--dry-run");
        Assert.Equal(0, fallback.ExitCode);
        Assert.Contains("falling back to cold-start", fallback.Output, StringComparison.Ordinal);
    }

    private static void WriteWeightedFixture(string directory)
    {
        File.WriteAllText(
            Path.Combine(directory, "WeightedTests.cs"),
            """
            using Xunit;

            public sealed class HeavyClass
            {
                [Fact]
                public async Task SlowWork() => await Task.Delay(120);
            }

            public sealed class LightA { [Fact] public void Fast() => Assert.True(true); }
            public sealed class LightB { [Fact] public void Fast() => Assert.True(true); }
            public sealed class LightC { [Fact] public void Fast() => Assert.True(true); }
            """);
    }
}
