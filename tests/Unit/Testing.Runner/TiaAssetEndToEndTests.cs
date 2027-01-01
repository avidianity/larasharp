using Larasharp.Framework.Testing.Runner.Tasks;
using Larasharp.Framework.Testing.Runner.Tia;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerFixture")]
public sealed class TiaAssetEndToEndTests
{
    private const string AssetItemsXml =
        """
          <ItemGroup>
            <None Remove="database/queries/**/*.sql;lang/en/*.json" />
            <Content Include="database/queries/**/*.sql" Link="database/queries/%(RecursiveDir)%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />
            <Content Include="lang/en/*.json" Link="lang/en/%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />
          </ItemGroup>
        """;

    [Fact]
    public async Task EditingSqlOrLangAssetOrAddingDriverOverrideInvalidatesOnlyDependentTests()
    {
        using var workspace = RunnerFixtureHarness.CreateAppTestWorkspace();
        var appProj = workspace.WriteClassLibraryProject("SampleAssets", AssetItemsXml);
        WriteAssetFiles(workspace.AppDir, orderSql: "SELECT 1;", orderLang: "{\"ok\":\"v1\"}");
        WriteSources(workspace.AppDir, workspace.TestDir, appProj, workspace.MarkerDir);

        var build = await workspace.BuildAsync();
        Assert.True(build.ExitCode == 0, build.Output);

        VerifyInProcessFileReadWeaving(workspace.Root, workspace.AppDir);

        // 1. Cold run records normalized output-dir SQL and lang JSON reads.
        var cold = await workspace.RunTestsAsync();
        Assert.True(cold.ExitCode == 0, cold.Output);
        var snapshot = new TiaStore(workspace.Root).LoadSnapshot();
        Assert.True(snapshot.FilesByPath.ContainsKey("app/database/queries/pgsql/find_order.sql"));
        Assert.True(snapshot.FilesByPath.ContainsKey("app/database/queries/pgsql/find_shipment.sql"));
        Assert.True(snapshot.FilesByPath.ContainsKey("app/lang/en/orders.json"));

        // 2. Edit find_order.sql -> only OrderAssetTests executes.
        WriteAssetFiles(workspace.AppDir, orderSql: "SELECT 2;", orderLang: "{\"ok\":\"v1\"}");
        await AssertOnlyOrderRunsAsync(workspace, rebuild: true);

        // 3. Edit lang/en/orders.json -> only OrderAssetTests executes.
        WriteAssetFiles(workspace.AppDir, orderSql: "SELECT 2;", orderLang: "{\"ok\":\"v2\"}");
        await AssertOnlyOrderRunsAsync(workspace, rebuild: true);

        // 4. Add driver-specific override sqlite/find_order.sql -> only OrderAssetTests executes.
        var sqliteDir = Path.Combine(workspace.AppDir, "database", "queries", "sqlite");
        Directory.CreateDirectory(sqliteDir);
        await File.WriteAllTextAsync(Path.Combine(sqliteDir, "find_order.sql"), "SELECT 2;", TestContext.Current.CancellationToken);
        await AssertOnlyOrderRunsAsync(workspace, rebuild: false);
    }

    private static async Task AssertOnlyOrderRunsAsync(RunnerFixtureHarness.AppTestWorkspace workspace, bool rebuild)
    {
        workspace.ClearMarkers();
        if (rebuild)
        {
            var build = await workspace.BuildAsync(noRestore: true).ConfigureAwait(false);
            Assert.True(build.ExitCode == 0, build.Output);
        }

        var run = await workspace.RunTestsAsync(runnerArgs: ["--affected"]).ConfigureAwait(false);
        Assert.True(run.ExitCode == 0, run.Output);
        Assert.Contains("Larasharp TIA: executed 1, replayed 1 passed, total 2", run.Output, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(workspace.MarkerDir, "order-asset-ran.txt")));
        Assert.False(File.Exists(Path.Combine(workspace.MarkerDir, "shipment-asset-ran.txt")));
    }

    private static void VerifyInProcessFileReadWeaving(string repoRoot, string appDir)
    {
        var weaveCacheDir = Path.Combine(repoRoot, ".larasharp", "tia", "cache");
        if (Directory.Exists(weaveCacheDir))
            Directory.Delete(weaveCacheDir, recursive: true);

        var inProcDir = Path.Combine(repoRoot, "inproc-assets");
        Directory.CreateDirectory(inProcDir);
        var appOutDll = Path.Combine(appDir, "bin", "Debug", "net11.0", "SampleAssets.dll");
        var inProcDll = Path.Combine(inProcDir, "SampleAssets.dll");
        File.Copy(appOutDll, inProcDll);
        File.Copy(Path.ChangeExtension(appOutDll, ".pdb"), Path.ChangeExtension(inProcDll, ".pdb"));
        Assert.True(TiaAssemblyWeaver.WeaveAssembly(inProcDll, repoRoot, out var wovenCount));
        Assert.True(wovenCount >= 3);
        Directory.Delete(inProcDir, recursive: true);
    }

    private static void WriteAssetFiles(string appDir, string orderSql, string orderLang)
    {
        var pgsqlDir = Path.Combine(appDir, "database", "queries", "pgsql");
        var langDir = Path.Combine(appDir, "lang", "en");
        Directory.CreateDirectory(pgsqlDir);
        Directory.CreateDirectory(langDir);
        File.WriteAllText(Path.Combine(pgsqlDir, "find_order.sql"), orderSql);
        File.WriteAllText(Path.Combine(pgsqlDir, "find_shipment.sql"), "SELECT 99;");
        File.WriteAllText(Path.Combine(langDir, "orders.json"), orderLang);
    }

    private static void WriteSources(string appDir, string testDir, string appProj, string markerDir)
    {
        File.WriteAllText(
            Path.Combine(appDir, "OrderAssets.cs"),
            """
            namespace SampleAssets;
            public static class OrderAssets
            {
                public static string LoadQuery() =>
                    File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "database", "queries", "pgsql", "find_order.sql"));

                public static Task<string> LoadMessagesAsync(CancellationToken ct) =>
                    File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "lang", "en", "orders.json"), ct);
            }
            """);

        File.WriteAllText(
            Path.Combine(appDir, "ShipmentAssets.cs"),
            """
            namespace SampleAssets;
            public static class ShipmentAssets
            {
                public static string LoadQuery() =>
                    File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "database", "queries", "pgsql", "find_shipment.sql"));
            }
            """);

        RunnerFixtureHarness.WriteProject(testDir, extraProjectReference: appProj);
        var escaped = markerDir.Replace("\\", "\\\\", StringComparison.Ordinal);
        File.WriteAllText(
            Path.Combine(testDir, "AssetTests.cs"),
            $$"""
            using SampleAssets;
            using Xunit;
            public sealed class OrderAssetTests
            {
                [Fact]
                public async Task LoadsOrderAssets()
                {
                    File.WriteAllText("{{escaped}}/order-asset-ran.txt", "1");
                    Assert.Contains("SELECT", OrderAssets.LoadQuery(), StringComparison.Ordinal);
                    Assert.Contains("ok", await OrderAssets.LoadMessagesAsync(CancellationToken.None), StringComparison.Ordinal);
                }
            }
            public sealed class ShipmentAssetTests
            {
                [Fact]
                public void LoadsShipmentAssets()
                {
                    File.WriteAllText("{{escaped}}/shipment-asset-ran.txt", "1");
                    Assert.Contains("99", ShipmentAssets.LoadQuery(), StringComparison.Ordinal);
                }
            }
            """);
    }
}
