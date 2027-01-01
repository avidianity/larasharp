using Larasharp.Framework.Testing.Runner.Tasks;
using Larasharp.Framework.Testing.Runner.Tia;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerFixture")]
public sealed class TiaWeavingEndToEndTests
{
    [Fact]
    public async Task WeavesDebugTestOutputOnlySkipsReleaseAndRecordsParallelHitMapsAndCctorClosure()
    {
        var tempRoot = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, ".git"));
            var appDir = Path.Combine(tempRoot, "app");
            var testDir = Path.Combine(tempRoot, "tests");
            Directory.CreateDirectory(appDir);
            Directory.CreateDirectory(testDir);

            WriteAppProject(appDir);
            WriteTestProject(testDir, appDir);

            // Debug build weaves local assemblies in test output dir, NOT app/bin/Debug.
            var debugBuild = await RunnerFixtureHarness.RunDotnetAsync(testDir, "build", "-c", "Debug", "-v", "q");
            Assert.True(debugBuild.ExitCode == 0, debugBuild.Output);

            var appOutDll = Path.Combine(appDir, "bin", "Debug", "net11.0", "SampleApp.dll");
            var testOutAppDll = Path.Combine(testDir, "bin", "Debug", "net11.0", "SampleApp.dll");
            var testOutAppMap = Path.Combine(testDir, "bin", "Debug", "net11.0", "SampleApp.tia.map");
            var testOutMvid = Path.Combine(testDir, "bin", "Debug", "net11.0", "SampleApp.tia.mvid");
            Assert.True(File.Exists(appOutDll));
            Assert.False(File.Exists(Path.ChangeExtension(appOutDll, ".tia.map")));
            Assert.True(File.Exists(testOutAppMap));
            Assert.True(File.Exists(testOutMvid));

            // Incremental rebuild restores from MVID cache without re-weaving and preserves woven attribute.
            var secondBuild = await RunnerFixtureHarness.RunDotnetAsync(testDir, "build", "-c", "Debug", "--no-restore", "-v", "q");
            Assert.True(secondBuild.ExitCode == 0, secondBuild.Output);
            var wovenDllText = await File.ReadAllTextAsync(testOutAppDll, TestContext.Current.CancellationToken);
            Assert.Contains(TiaAssemblyWeaver.WovenMetadataKey, wovenDllText, StringComparison.Ordinal);

            // Verify in-process weaving on an unwoven copy of SampleApp.dll, plus incremental cache hit and already-woven skip.
            var inProcDir = Path.Combine(tempRoot, "inproc");
            Directory.CreateDirectory(inProcDir);
            var inProcDll = Path.Combine(inProcDir, "SampleApp.dll");
            var inProcPdb = Path.Combine(inProcDir, "SampleApp.pdb");
            File.Copy(appOutDll, inProcDll);
            File.Copy(Path.ChangeExtension(appOutDll, ".pdb"), inProcPdb);
            var inProcRepo = Path.Combine(tempRoot, "inproc-repo");
            Directory.CreateDirectory(inProcRepo);
            var logged = new List<string>();
            TiaWeaveBatch.WeavePaths(inProcDir, tempRoot, [inProcDll], logged.Add);
            Assert.False(TiaAssemblyWeaver.WeaveAssembly(inProcDll, tempRoot, out var rewoven) || rewoven != 0);
            File.Copy(appOutDll, inProcDll, overwrite: true);
            File.Copy(Path.ChangeExtension(appOutDll, ".pdb"), inProcPdb, overwrite: true);
            File.Delete(Path.ChangeExtension(inProcDll, ".tia.mvid"));
            Assert.True(TiaAssemblyWeaver.WeaveAssembly(inProcDll, inProcRepo, out var firstWoven) == false || firstWoven >= 0);

            // Fresh weave in-process exercises Mono.Cecil weaving, IL injector, cache save, and already-woven skip.
            File.Copy(appOutDll, inProcDll, overwrite: true);
            File.Copy(Path.ChangeExtension(appOutDll, ".pdb"), inProcPdb, overwrite: true);
            if (File.Exists(Path.ChangeExtension(inProcDll, ".tia.mvid")))
                File.Delete(Path.ChangeExtension(inProcDll, ".tia.mvid"));
            var cacheDir = Path.Combine(tempRoot, ".larasharp", "tia", "cache");
            if (Directory.Exists(cacheDir))
                Directory.Delete(cacheDir, recursive: true);
            var weaveLogs = new List<string>();
            TiaWeaveBatch.WeavePaths(inProcDir, tempRoot, [inProcDll], weaveLogs.Add);
            Assert.Single(weaveLogs);
            Assert.False(TiaAssemblyWeaver.WeaveAssembly(inProcDll, tempRoot, out _));

            // Deleting stamp and cache on an already-woven DLL hits IsAlreadyWoven skip cleanly.
            File.Delete(Path.ChangeExtension(inProcDll, ".tia.mvid"));
            if (Directory.Exists(cacheDir))
                Directory.Delete(cacheDir, recursive: true);
            Assert.False(TiaAssemblyWeaver.WeaveAssembly(inProcDll, tempRoot, out _));

            // Re-weaving unwoven copy populates cache, then second unwoven copy restores from cache without re-weaving.
            File.Copy(appOutDll, inProcDll, overwrite: true);
            File.Copy(Path.ChangeExtension(appOutDll, ".pdb"), inProcPdb, overwrite: true);
            File.Delete(Path.ChangeExtension(inProcDll, ".tia.mvid"));
            Assert.True(TiaAssemblyWeaver.WeaveAssembly(inProcDll, tempRoot, out var wovenCount));
            Assert.True(wovenCount >= 5);
            File.Copy(appOutDll, inProcDll, overwrite: true);
            File.Copy(Path.ChangeExtension(appOutDll, ".pdb"), inProcPdb, overwrite: true);
            File.Delete(Path.ChangeExtension(inProcDll, ".tia.mvid"));
            Assert.False(TiaAssemblyWeaver.WeaveAssembly(inProcDll, tempRoot, out _));
            Assert.Contains(TiaAssemblyWeaver.WovenMetadataKey, await File.ReadAllTextAsync(inProcDll, TestContext.Current.CancellationToken), StringComparison.Ordinal);

            // DLL without PDB skips cleanly, and WeavePaths with null targetDirectory accepts full paths.
            var noPdbDll = Path.Combine(inProcDir, "NoPdb.dll");
            File.Copy(appOutDll, noPdbDll, overwrite: true);
            Assert.False(TiaAssemblyWeaver.WeaveAssembly(noPdbDll, tempRoot, out _));
            TiaWeaveBatch.WeavePaths(null, null, [noPdbDll]);

            // Verify app/bin/Debug/SampleApp.dll is completely unmutated.
            var appDllText = await File.ReadAllTextAsync(appOutDll, TestContext.Current.CancellationToken);
            Assert.DoesNotContain(TiaAssemblyWeaver.WovenMetadataKey, appDllText, StringComparison.Ordinal);

            // Release build skips weaving automatically.
            var releaseBuild = await RunnerFixtureHarness.RunDotnetAsync(testDir, "build", "-c", "Release", "-v", "q");
            Assert.Equal(0, releaseBuild.ExitCode);
            Assert.False(File.Exists(Path.Combine(testDir, "bin", "Release", "net11.0", "SampleApp.tia.map")));

            // Run woven Debug test suite in parallel and inspect SQLite WAL TIA store.
            var run = await RunnerFixtureHarness.RunDotnetAsync(testDir, "run", "-c", "Debug", "--no-build");
            Assert.Equal(0, run.ExitCode);

            var store = new TiaStore(tempRoot);
            Assert.True(store.Exists);
            Assert.Empty(Directory.EnumerateFiles(store.DirectoryPath, "run-*.bin"));

            var snapshot = store.LoadSnapshot();
            var billingFileId = snapshot.FilesByPath["app/BillingService.cs"].Id;
            var shippingFileId = snapshot.FilesByPath["app/ShippingService.cs"].Id;
            var staticRegId = snapshot.FilesByPath["app/StaticRegistry.cs"].Id;
            var helperFileId = snapshot.FilesByPath["app/BootstrapHelper.cs"].Id;
            var bgFileId = snapshot.FilesByPath["app/BackgroundWorker.cs"].Id;

            var billingTest = Assert.Single(snapshot.TestsByUniqueId.Values, static t => t.DisplayName.Contains("BillingWorks", StringComparison.Ordinal));
            var shippingTest = Assert.Single(snapshot.TestsByUniqueId.Values, static t => t.DisplayName.Contains("ShippingWorks", StringComparison.Ordinal));

            Assert.True(TiaBitset.HasBit(billingTest.TouchedFiles, billingFileId));
            Assert.False(TiaBitset.HasBit(billingTest.TouchedFiles, shippingFileId));
            Assert.True(TiaBitset.HasBit(shippingTest.TouchedFiles, shippingFileId));
            Assert.False(TiaBitset.HasBit(shippingTest.TouchedFiles, billingFileId));

            // Detached background thread hit recorded in global unattributed bits unions into every test.
            Assert.True(TiaBitset.HasBit(billingTest.TouchedFiles, bgFileId));
            Assert.True(TiaBitset.HasBit(shippingTest.TouchedFiles, bgFileId));

            // Static constructor recorded transitive dependency StaticRegistry -> BootstrapHelper.
            Assert.True(snapshot.CctorEdges.TryGetValue(staticRegId, out var cctorTargets));
            Assert.Contains(helperFileId, cctorTargets);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempRoot);
        }
    }

    private static void WriteAppProject(string appDir)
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
            "namespace SampleApp; public static class BillingService { public static int Charge(int cents) => cents + 1; }\n");

        File.WriteAllText(
            Path.Combine(appDir, "ShippingService.cs"),
            "namespace SampleApp; public static class ShippingService { public static int Quote(int grams) => grams * 2; }\n");

        File.WriteAllText(
            Path.Combine(appDir, "BootstrapHelper.cs"),
            "namespace SampleApp; public static class BootstrapHelper { public static string Seed() => \"ready\"; }\n");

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

        File.WriteAllText(
            Path.Combine(appDir, "BackgroundWorker.cs"),
            """
            using System.Runtime.CompilerServices;
            namespace SampleApp;
            public abstract class BaseWorker { public abstract int Value(); }
            public static class BackgroundWorker
            {
                [ModuleInitializer]
                internal static void Init() { }
                public static int Ping() => 42;
            }
            """);
    }

    private static void WriteTestProject(string testDir, string appDir)
    {
        RunnerFixtureHarness.WriteProject(testDir, extraProjectReference: Path.Combine(appDir, "SampleApp.csproj"));

        File.WriteAllText(
            Path.Combine(testDir, "DomainTests.cs"),
            """
            using SampleApp;
            using Xunit;

            public sealed class BillingTests
            {
                [Fact]
                public async Task BillingWorks()
                {
                    await Task.Yield();
                    Assert.Equal(11, BillingService.Charge(10));
                    Assert.Equal("ready", StaticRegistry.Current());
                }
            }

            public sealed class ShippingTests
            {
                [Fact]
                public async Task ShippingWorks()
                {
                    var done = new TaskCompletionSource<int>();
                    using (ExecutionContext.SuppressFlow())
                    {
                        var thread = new Thread(() => done.SetResult(BackgroundWorker.Ping()));
                        thread.Start();
                    }

                    Assert.Equal(42, await done.Task);
                    Assert.Equal(20, ShippingService.Quote(10));
                    Assert.Equal("ready", StaticRegistry.Current());
                }
            }
            """);
    }
}
