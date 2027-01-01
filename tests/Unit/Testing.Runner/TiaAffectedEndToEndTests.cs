using Larasharp.Framework.Testing.Runner.Tia;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerFixture")]
public sealed class TiaAffectedEndToEndTests
{
    [Fact]
    public async Task AffectedModeReplaysUntouchedWithoutFixturesRerunsFailedTracksSkipsPrunesDeletedAndGuardsCi()
    {
        var tempRoot = RunnerFixtureHarness.CreateTempDirectory();
        var markerDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, ".git"));
            var appDir = Path.Combine(tempRoot, "app");
            var testDir = Path.Combine(tempRoot, "tests");
            Directory.CreateDirectory(appDir);
            Directory.CreateDirectory(testDir);

            WriteApp(appDir, billingDelta: 1, cctorSeed: "ready");
            WriteTests(testDir, appDir, markerDir, includeDeletableTest: true, skipPendingTest: true);

            var build = await RunnerFixtureHarness.RunDotnetAsync(testDir, RunnerFixtureHarness.NoCiEnvironment, "build", "-c", "Debug", "-v", "q");
            Assert.True(build.ExitCode == 0, build.Output);

            // 1. Cold full run records hit-maps and constructs fixtures.
            var cold = await RunnerFixtureHarness.RunDotnetAsync(testDir, RunnerFixtureHarness.NoCiEnvironment, "run", "-c", "Debug", "--no-build");
            Assert.True(cold.ExitCode == 0, cold.Output);
            Assert.True(File.Exists(Path.Combine(markerDir, "shipping-class-fixture.txt")));
            Assert.True(File.Exists(Path.Combine(markerDir, "shipping-collection-fixture.txt")));

            // 2. CI guard blocks --affected in CI unless --tia-allow-ci is set.
            var ciEnv = new Dictionary<string, string?>(RunnerFixtureHarness.NoCiEnvironment, StringComparer.Ordinal) { ["CI"] = "true" };
            var ciBlocked = await RunnerFixtureHarness.RunDotnetAsync(testDir, ciEnv, "run", "-c", "Debug", "--no-build", "--", "--affected");
            Assert.NotEqual(0, ciBlocked.ExitCode);
            Assert.Contains("--tia-allow-ci", ciBlocked.Output, StringComparison.Ordinal);

            var ciAllowed = await RunnerFixtureHarness.RunDotnetAsync(testDir, ciEnv, "run", "-c", "Debug", "--no-build", "--", "--affected", "--tia-allow-ci");
            Assert.True(ciAllowed.ExitCode == 0, ciAllowed.Output);

            // 3. Zero-change --affected run: only [TiaAlwaysRun] executes; Shipping fixtures are NOT constructed!
            ClearMarkers(markerDir);
            var warmZero = await RunnerFixtureHarness.RunDotnetAsync(testDir, RunnerFixtureHarness.NoCiEnvironment, "run", "-c", "Debug", "--no-build", "--", "--affected");
            Assert.True(warmZero.ExitCode == 0, warmZero.Output);
            Assert.Contains("Larasharp TIA: executed 1, replayed 3 passed, 1 skipped, total 5", warmZero.Output, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(markerDir, "shipping-class-fixture.txt")));
            Assert.False(File.Exists(Path.Combine(markerDir, "shipping-collection-fixture.txt")));
            Assert.False(File.Exists(Path.Combine(markerDir, "billing-ran.txt")));
            Assert.True(File.Exists(Path.Combine(markerDir, "always-ran.txt")));

            // 4. Edit BillingService.cs -> only BillingTests + [TiaAlwaysRun] run; Shipping fixtures still bypassed!
            ClearMarkers(markerDir);
            WriteApp(appDir, billingDelta: 2, cctorSeed: "ready");
            var rebuild1 = await RunnerFixtureHarness.RunDotnetAsync(testDir, RunnerFixtureHarness.NoCiEnvironment, "build", "-c", "Debug", "--no-restore", "-v", "q");
            Assert.True(rebuild1.ExitCode == 0, rebuild1.Output);

            // Explain prints reasons without running tests.
            var explain = await RunnerFixtureHarness.RunDotnetAsync(testDir, RunnerFixtureHarness.NoCiEnvironment, "run", "-c", "Debug", "--no-build", "--", "--affected", "--tia-explain");
            Assert.True(explain.ExitCode == 0, explain.Output);
            Assert.Contains("[RUN]", explain.Output, StringComparison.Ordinal);
            Assert.Contains("[REPLAY(PASS)]", explain.Output, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(markerDir, "billing-ran.txt")));

            // BillingTests now fails (expects 11, gets 12); Shipping still replays!
            var failedRun = await RunnerFixtureHarness.RunDotnetAsync(testDir, RunnerFixtureHarness.NoCiEnvironment, "run", "-c", "Debug", "--no-build", "--", "--affected");
            Assert.NotEqual(0, failedRun.ExitCode);
            Assert.True(File.Exists(Path.Combine(markerDir, "billing-ran.txt")));
            Assert.False(File.Exists(Path.Combine(markerDir, "shipping-class-fixture.txt")));

            // 5. With ZERO file changes, previously failed BillingTests MUST still re-run!
            ClearMarkers(markerDir);
            var rerunFailed = await RunnerFixtureHarness.RunDotnetAsync(testDir, RunnerFixtureHarness.NoCiEnvironment, "run", "-c", "Debug", "--no-build", "--", "--affected");
            Assert.NotEqual(0, rerunFailed.ExitCode);
            Assert.True(File.Exists(Path.Combine(markerDir, "billing-ran.txt")));
            Assert.False(File.Exists(Path.Combine(markerDir, "shipping-class-fixture.txt")));

            // Fix BillingService.cs -> BillingTests turns green; next run replays it.
            WriteApp(appDir, billingDelta: 1, cctorSeed: "ready");
            var rebuildFix = await RunnerFixtureHarness.RunDotnetAsync(testDir, RunnerFixtureHarness.NoCiEnvironment, "build", "-c", "Debug", "--no-restore", "-v", "q");
            Assert.True(rebuildFix.ExitCode == 0, rebuildFix.Output);
            var fixedRun = await RunnerFixtureHarness.RunDotnetAsync(testDir, RunnerFixtureHarness.NoCiEnvironment, "run", "-c", "Debug", "--no-build", "--", "--affected");
            Assert.True(fixedRun.ExitCode == 0, fixedRun.Output);

            // 6. --no-cache forces live execution of every test (constructs Shipping fixtures!).
            ClearMarkers(markerDir);
            var noCache = await RunnerFixtureHarness.RunDotnetAsync(testDir, RunnerFixtureHarness.NoCiEnvironment, "run", "-c", "Debug", "--no-build", "--", "--affected", "--no-cache");
            Assert.True(noCache.ExitCode == 0, noCache.Output);
            Assert.Contains("Larasharp TIA: executed 5, replayed 0 passed, total 5", noCache.Output, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(markerDir, "shipping-class-fixture.txt")));
            Assert.True(File.Exists(Path.Combine(markerDir, "shipping-collection-fixture.txt")));

            // 7. Delete a test and un-skip the skipped test -> deleted test pruned from tia.db, unskipped test runs live!
            WriteTests(testDir, appDir, markerDir, includeDeletableTest: false, skipPendingTest: false);
            var rebuildEdit = await RunnerFixtureHarness.RunDotnetAsync(testDir, RunnerFixtureHarness.NoCiEnvironment, "build", "-c", "Debug", "--no-restore", "-v", "q");
            Assert.True(rebuildEdit.ExitCode == 0, rebuildEdit.Output);
            var afterEdit = await RunnerFixtureHarness.RunDotnetAsync(testDir, RunnerFixtureHarness.NoCiEnvironment, "run", "-c", "Debug", "--no-build", "--", "--affected");
            Assert.True(afterEdit.ExitCode == 0, afterEdit.Output);

            var snapshot = new TiaStore(tempRoot).LoadSnapshot();
            Assert.Equal(4, snapshot.TestsByUniqueId.Count);
            Assert.DoesNotContain(snapshot.TestsByUniqueId.Values, static t => t.DisplayName.Contains("DeletableTest", StringComparison.Ordinal));
            var unskipped = Assert.Single(snapshot.TestsByUniqueId.Values, static t => t.DisplayName.Contains("PendingSkippedTest", StringComparison.Ordinal));
            Assert.Equal(TiaTestOutcome.Passed, unskipped.LastOutcome);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempRoot);
            RunnerFixtureHarness.TryDeleteDirectory(markerDir);
        }
    }

    private static void ClearMarkers(string markerDir)
    {
        foreach (var file in Directory.EnumerateFiles(markerDir))
            File.Delete(file);
    }

    private static void WriteApp(string appDir, int billingDelta, string cctorSeed)
    {
        File.WriteAllText(
            Path.Combine(appDir, "SampleApp.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <RestorePackagesWithLockFile>false</RestorePackagesWithLockFile>
              </PropertyGroup>
            </Project>
            """);

        File.WriteAllText(
            Path.Combine(appDir, "BillingService.cs"),
            $"namespace SampleApp; public static class BillingService {{ public static int Charge(int cents) => cents + {billingDelta}; }}\n");

        File.WriteAllText(
            Path.Combine(appDir, "ShippingService.cs"),
            "namespace SampleApp; public static class ShippingService { public static int Quote(int grams) => grams * 2; }\n");

        File.WriteAllText(
            Path.Combine(appDir, "BootstrapHelper.cs"),
            $"namespace SampleApp; public static class BootstrapHelper {{ public static string Seed() => \"{cctorSeed}\"; }}\n");

        File.WriteAllText(
            Path.Combine(appDir, "StaticRegistry.cs"),
            """
            namespace SampleApp;
            public static class StaticRegistry
            {
                private static readonly string Value = BootstrapHelper.Seed();
                public static string Current() => Value;
            }
            """);
    }

    private static void WriteTests(string testDir, string appDir, string markerDir, bool includeDeletableTest, bool skipPendingTest)
    {
        RunnerFixtureHarness.WriteProject(testDir, extraProjectReference: Path.Combine(appDir, "SampleApp.csproj"));
        var escapedMarkers = markerDir.Replace("\\", "\\\\", StringComparison.Ordinal);

        File.WriteAllText(
            Path.Combine(testDir, "BillingTests.cs"),
            $$"""
            using SampleApp;
            using Xunit;

            public sealed class BillingTests
            {
                [Fact]
                public void BillingCharges()
                {
                    File.WriteAllText("{{escapedMarkers}}/billing-ran.txt", "1");
                    Assert.Equal(11, BillingService.Charge(10));
                    Assert.Equal("ready", StaticRegistry.Current());
                }
            }
            """);

        File.WriteAllText(
            Path.Combine(testDir, "ShippingTests.cs"),
            $$"""
            using SampleApp;
            using Xunit;

            public sealed class ShippingClassFixture
            {
                public ShippingClassFixture() => File.WriteAllText("{{escapedMarkers}}/shipping-class-fixture.txt", "1");
            }

            public sealed class ShippingCollectionFixture
            {
                public ShippingCollectionFixture() => File.WriteAllText("{{escapedMarkers}}/shipping-collection-fixture.txt", "1");
            }

            [CollectionDefinition("ShippingCollection")]
            public sealed class ShippingCollectionDefinition : ICollectionFixture<ShippingCollectionFixture>;

            [Collection("ShippingCollection")]
            public sealed class ShippingTests(ShippingClassFixture classFixture, ShippingCollectionFixture collectionFixture)
                : IClassFixture<ShippingClassFixture>
            {
                [Fact]
                public void ShippingQuotes()
                {
                    Assert.NotNull(classFixture);
                    Assert.NotNull(collectionFixture);
                    Assert.Equal(20, ShippingService.Quote(10));
                }
            }
            """);

        var skipAttr = skipPendingTest ? "[Fact(Skip = \"waiting\")]" : "[Fact]";
        var deletableBlock = includeDeletableTest
            ? """
                [Fact]
                public void DeletableTest() => Assert.True(true);
            """
            : string.Empty;

        File.WriteAllText(
            Path.Combine(testDir, "MiscTests.cs"),
            $$"""
            using Larasharp.Framework.Testing.Runner;
            using Xunit;

            public sealed class MiscTests
            {
                [Fact]
                [TiaAlwaysRun]
                public void AlwaysRuns()
                {
                    File.WriteAllText("{{escapedMarkers}}/always-ran.txt", "1");
                    Assert.True(true);
                }

                {{skipAttr}}
                public void PendingSkippedTest() => Assert.True(true);

            {{deletableBlock}}
            }
            """);
    }
}
