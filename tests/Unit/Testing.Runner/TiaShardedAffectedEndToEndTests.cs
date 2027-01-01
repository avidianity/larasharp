using System.Text.Json;
using Larasharp.Framework.Testing.Runner.Timings;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerFixture")]
public sealed class TiaShardedAffectedEndToEndTests
{
    [Fact]
    public async Task ComposesAffectedAndShardingWithPartialTimingsEmptyShardsAndUserFiltersWithoutLeaks()
    {
        using var workspace = RunnerFixtureHarness.CreateAppTestWorkspace();
        var appProj = workspace.WriteClassLibraryProject("SampleCompose");
        WriteAppSources(workspace.AppDir, billingBonus: 1, shippingBonus: 1);
        WriteTestSources(workspace.TestDir, appProj, workspace.MarkerDir);

        var build = await workspace.BuildAsync();
        Assert.True(build.ExitCode == 0, build.Output);

        // 1. Cold full run populates TIA baseline and timing observation.
        var coldObsPath = Path.Combine(workspace.Root, "cold-timings.json");
        var cold = await workspace.RunTestsAsync(runnerArgs: ["--timings-out", coldObsPath]);
        Assert.True(cold.ExitCode == 0, cold.Output);

        var ct = TestContext.Current.CancellationToken;
        var manifestPath = Path.Combine(workspace.Root, "timings-manifest.json");
        var coldObs = JsonSerializer.Deserialize(await File.ReadAllTextAsync(coldObsPath, ct), TimingJsonContext.Default.TimingObservationFile)!;
        WriteKnownManifest(manifestPath, coldObs.Project);

        // 2. Edit ONLY Billing.cs -> 2 of 4 methods in BillingSuite impacted; 3 shards => 1 active partial shard + 2 empty shards!
        WriteAppSources(workspace.AppDir, billingBonus: 2, shippingBonus: 1);
        var rebuildBilling = await workspace.BuildAsync(noRestore: true);
        Assert.True(rebuildBilling.ExitCode == 0, rebuildBilling.Output);

        workspace.ClearMarkers();
        var shardPaths = new string[3];
        for (var i = 1; i <= 3; i++)
        {
            shardPaths[i - 1] = Path.Combine(workspace.Root, $"billing-shard-{i}.json");
            var run = await workspace.RunTestsAsync(
                runnerArgs: ["--affected", "--shard", $"{i}/3", "--timings-in", manifestPath, "--timings-out", shardPaths[i - 1]]);
            Assert.True(run.ExitCode == 0, $"Shard {i}/3 failed:\n{run.Output}");
        }

        // Only the 2 Billing-touching methods ran across all 3 shards (zero duplicates, zero unaffected tests).
        var executedAfterBilling = ReadMarkers(workspace.MarkerDir);
        Assert.Equal(["billing-1", "billing-2"], executedAfterBilling);

        var shardObservations = shardPaths
            .Select(static p => JsonSerializer.Deserialize(File.ReadAllText(p), TimingJsonContext.Default.TimingObservationFile)!)
            .ToArray();
        Assert.All(shardObservations, static obs => Assert.False(obs.CompleteSelection));
        var activeObs = Assert.Single(shardObservations, static obs => obs.Classes.Count > 0);
        Assert.Equal(2, shardObservations.Count(static obs => obs.Classes.Count == 0));

        var partialBilling = Assert.Single(activeObs.Classes);
        Assert.True(partialBilling.Partial);
        Assert.Equal(2, partialBilling.ExecutedTests);
        Assert.Equal(4, partialBilling.DiscoveredTests);

        // Pending hit-map artifact was written without mutating tia.db baseline for sibling shards.
        Assert.NotEmpty(Directory.EnumerateFiles(Path.Combine(workspace.Root, ".larasharp", "tia"), "run-*.bin"));

        // Merging partial shard fragments preserves full-class EMA timings and does not prune untouched classes.
        var (merged, _, pruned) = TimingManifestMerger.MergeFiles(shardPaths, manifestPath, 0.3);
        Assert.Equal(0, pruned);
        Assert.Equal(4000.0, merged.Projects[coldObs.Project].Classes["BillingSuite"].EmaMs);
        Assert.True(merged.Projects[coldObs.Project].Classes.ContainsKey("ShippingSuite"));

        // 3. Edit Shipping.cs too (now BOTH BillingSuite and ShippingSuite are impacted).
        WriteAppSources(workspace.AppDir, billingBonus: 2, shippingBonus: 2);
        var rebuildBoth = await workspace.BuildAsync(noRestore: true);
        Assert.True(rebuildBoth.ExitCode == 0, rebuildBoth.Output);

        // Combine user filter (--filter-class BillingSuite) + --affected --shard 1/2 and 2/2:
        // ShippingSuite must NEVER leak via OR-filter, and no method duplicates across shards.
        workspace.ClearMarkers();
        for (var i = 1; i <= 2; i++)
        {
            var run = await workspace.RunTestsAsync(
                runnerArgs: ["--filter-class", "BillingSuite", "--affected", "--shard", $"{i}/2"]);
            Assert.True(run.ExitCode == 0, run.Output);
        }

        Assert.Equal(["billing-1", "billing-2"], ReadMarkers(workspace.MarkerDir));

        // Without user filter, shards 1/2 and 2/2 partition BillingSuite and ShippingSuite with zero overlap and no CatalogSuite.
        workspace.ClearMarkers();
        var s1 = await workspace.RunTestsAsync(runnerArgs: ["--affected", "--shard", "1/2", "--timings-in", manifestPath]);
        Assert.True(s1.ExitCode == 0, s1.Output);
        var s1Markers = ReadMarkers(workspace.MarkerDir);
        workspace.ClearMarkers();
        var s2 = await workspace.RunTestsAsync(runnerArgs: ["--affected", "--shard", "2/2", "--timings-in", manifestPath]);
        Assert.True(s2.ExitCode == 0, s2.Output);
        var s2Markers = ReadMarkers(workspace.MarkerDir);

        Assert.NotEmpty(s1Markers);
        Assert.NotEmpty(s2Markers);
        Assert.Empty(s1Markers.Intersect(s2Markers, StringComparer.Ordinal));
        var combined = s1Markers.Concat(s2Markers).OrderBy(static x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(["billing-1", "billing-2", "shipping-1", "shipping-2"], combined);

        // 4. Refresh baseline with full run, then verify 0 affected tests across all shards exit 0 with empty timing fragments.
        var refresh = await workspace.RunTestsAsync();
        Assert.True(refresh.ExitCode == 0, refresh.Output);
        workspace.ClearMarkers();
        var emptyOut = Path.Combine(workspace.Root, "zero-affected.json");
        var zeroRun = await workspace.RunTestsAsync(runnerArgs: ["--affected", "--shard", "1/2", "--timings-out", emptyOut]);
        Assert.True(zeroRun.ExitCode == 0, zeroRun.Output);
        Assert.Empty(ReadMarkers(workspace.MarkerDir));
        var zeroObs = JsonSerializer.Deserialize(await File.ReadAllTextAsync(emptyOut, ct), TimingJsonContext.Default.TimingObservationFile)!;
        Assert.Empty(zeroObs.Classes);
        Assert.False(zeroObs.CompleteSelection);
    }

    private static void WriteKnownManifest(string path, string projectKey) =>
        TimingManifestMerger.WriteAtomic(
            path,
            new TimingManifest(
                TimingManifest.CurrentSchema,
                new SortedDictionary<string, ProjectTimingManifest>(StringComparer.Ordinal)
                {
                    [projectKey] = new ProjectTimingManifest(
                        new SortedDictionary<string, ClassTimingEntry>(StringComparer.Ordinal)
                        {
                            ["BillingSuite"] = new ClassTimingEntry(4000.0, 5, 4, 4000),
                            ["ShippingSuite"] = new ClassTimingEntry(1500.0, 5, 2, 1500),
                            ["CatalogSuite"] = new ClassTimingEntry(1500.0, 5, 2, 1500),
                        },
                        new SortedDictionary<string, CollectionOverheadEntry>(StringComparer.Ordinal)),
                }));

    private static string[] ReadMarkers(string markerDir) =>
        Directory.EnumerateFiles(markerDir, "*.txt")
            .Select(static f => Path.GetFileNameWithoutExtension(f))
            .OrderBy(static n => n, StringComparer.Ordinal)
            .ToArray();

    private static void WriteAppSources(string appDir, int billingBonus, int shippingBonus)
    {
        File.WriteAllText(
            Path.Combine(appDir, "Billing.cs"),
            $"namespace SampleCompose; public static class Billing {{ public static int Calc(int x) => x + {billingBonus}; }}\n");
        File.WriteAllText(
            Path.Combine(appDir, "Shipping.cs"),
            $"namespace SampleCompose; public static class Shipping {{ public static int Weight(int x) => x + {shippingBonus}; }}\n");
        File.WriteAllText(
            Path.Combine(appDir, "Catalog.cs"),
            "namespace SampleCompose; public static class Catalog { public static string Name() => \"Widget\"; }\n");
    }

    private static void WriteTestSources(string testDir, string appProj, string markerDir)
    {
        RunnerFixtureHarness.WriteProject(testDir, extraProjectReference: appProj);
        var escaped = markerDir.Replace("\\", "\\\\", StringComparison.Ordinal);

        File.WriteAllText(
            Path.Combine(testDir, "Suites.cs"),
            $$"""
            using SampleCompose;
            using Xunit;

            public sealed class BillingSuite
            {
                [Fact]
                public void BillingOne()
                {
                    File.WriteAllText("{{escaped}}/billing-1.txt", "1");
                    Assert.True(Billing.Calc(1) > 0);
                }

                [Fact]
                public void BillingTwo()
                {
                    File.WriteAllText("{{escaped}}/billing-2.txt", "1");
                    Assert.True(Billing.Calc(2) > 0);
                }

                [Fact]
                public void CatalogViaBillingOne()
                {
                    File.WriteAllText("{{escaped}}/billing-cat-1.txt", "1");
                    Assert.Equal("Widget", Catalog.Name());
                }

                [Fact]
                public void CatalogViaBillingTwo()
                {
                    File.WriteAllText("{{escaped}}/billing-cat-2.txt", "1");
                    Assert.Equal("Widget", Catalog.Name());
                }
            }

            public sealed class ShippingSuite
            {
                [Fact]
                public void ShippingOne()
                {
                    File.WriteAllText("{{escaped}}/shipping-1.txt", "1");
                    Assert.True(Shipping.Weight(1) > 0);
                }

                [Fact]
                public void ShippingTwo()
                {
                    File.WriteAllText("{{escaped}}/shipping-2.txt", "1");
                    Assert.True(Shipping.Weight(2) > 0);
                }
            }

            public sealed class CatalogSuite
            {
                [Fact]
                public void CatalogOne()
                {
                    File.WriteAllText("{{escaped}}/catalog-1.txt", "1");
                    Assert.Equal("Widget", Catalog.Name());
                }

                [Fact]
                public void CatalogTwo()
                {
                    File.WriteAllText("{{escaped}}/catalog-2.txt", "1");
                    Assert.Equal("Widget", Catalog.Name());
                }
            }
            """);
    }
}
