using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Http;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing.Runner;
using Larasharp.Framework.Testing.Runner.Cli;
using Larasharp.Framework.Testing.Runner.Tia;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerSession")]
public sealed class TiaAssetTrackingTests
{
    [Fact]
    public void AssetReadObserverNotifiesOnSqlCacheHitMessageCatalogAndSettingsLoader()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            // No subscriber active -> single null check no-op.
            AssetReadObserver.Notify(Path.Combine(tempDir, "ignored.sql"));
            AssetReadObserver.Notify(null);
            AssetReadObserver.Notify("   ");

            var observed = new List<string>();
            using var sub = AssetReadObserver.Subscribe(observed.Add);

            // Nested subscription restores outer subscription cleanly and disposes idempotently.
            var innerObserved = new List<string>();
            using (var inner = AssetReadObserver.Subscribe(innerObserved.Add))
            {
                AssetReadObserver.Notify("nested.sql");
                inner.Dispose();
            }

            Assert.Equal(["nested.sql"], innerObserved);
            Assert.Empty(observed);

            // 1. SqlFileCatalog notifies on BOTH first read AND cached Disk read!
            var queriesRoot = Path.Combine(tempDir, "database", "queries");
            var sqliteDir = Path.Combine(queriesRoot, "sqlite");
            Directory.CreateDirectory(sqliteDir);
            var sqlFile = Path.Combine(sqliteDir, "find_order.sql");
            File.WriteAllText(sqlFile, "SELECT 1;");

            Assert.Equal("SELECT 1;", SqlFileCatalog.Read(queriesRoot, "sqlite", "find_order"));
            Assert.Equal("SELECT 1;", SqlFileCatalog.Read(queriesRoot, "sqlite", "find_order"));
            Assert.Equal(2, observed.Count(p => string.Equals(p, sqlFile, StringComparison.Ordinal)));

            // 2. MessageCatalog notifies for each lang/en/*.json file.
            var langDir = Path.Combine(tempDir, "lang", "en");
            Directory.CreateDirectory(langDir);
            var langFile = Path.Combine(langDir, "orders.json");
            File.WriteAllText(langFile, "{\"created\":\"Order created.\"}");

            var catalog = MessageCatalog.Load(tempDir);
            Assert.Equal("Order created.", catalog.Get("orders.created"));
            Assert.Contains(langFile, observed);

            // 3. SettingsStore notifies on ReadFileRaw.
            var envFile = Path.Combine(tempDir, ".env.test");
            File.WriteAllText(envFile, "APP_NAME=TestApp\n");
            var raw = SettingsStore.ReadFileRaw(envFile);
            Assert.Equal("TestApp", raw["APP_NAME"]);
            Assert.Contains(envFile, observed);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void RuntimeNormalizesRootAndSubprojectOutputCopiesAndProbeReturnsUnchangedPath()
    {
        var tempRoot = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            var appSqlDir = Path.Combine(tempRoot, "app", "database", "queries", "sqlite");
            var rootLangDir = Path.Combine(tempRoot, "lang", "en");
            var outDir = Path.Combine(tempRoot, "tests", "bin", "Debug", "net11.0");
            Directory.CreateDirectory(appSqlDir);
            Directory.CreateDirectory(rootLangDir);
            Directory.CreateDirectory(Path.Combine(outDir, "database", "queries", "sqlite"));
            Directory.CreateDirectory(Path.Combine(outDir, "lang", "en"));

            File.WriteAllText(Path.Combine(appSqlDir, "find_order.sql"), "SELECT 1;");
            File.WriteAllText(Path.Combine(rootLangDir, "orders.json"), "{}");
            var copiedSql = Path.Combine(outDir, "database", "queries", "sqlite", "find_order.sql");
            var copiedLang = Path.Combine(outDir, "lang", "en", "orders.json");
            File.WriteAllText(copiedSql, "SELECT 1;");
            File.WriteAllText(copiedLang, "{}");

            using var runtime = TiaRuntime.BeginSession(tempRoot, outDir);
            var scope = runtime.GetOrCreateTestScope("asset-test-1");
            using (TiaRuntime.PushExplicitScope(scope))
            {
                AssetReadObserver.Notify(copiedSql);
                Assert.Equal(copiedLang, TiaProbe.TrackFileRead(copiedLang));
                Assert.Equal(string.Empty, TiaProbe.TrackFileRead(string.Empty));
            }

            var table = runtime.SnapshotFileTable();
            var sqlId = Assert.Single(table, static p => p.Value == "app/database/queries/sqlite/find_order.sql").Key;
            var langId = Assert.Single(table, static p => p.Value == "lang/en/orders.json").Key;
            var bits = scope.Snapshot();
            Assert.True(TiaBitset.HasBit(bits, sqlId));
            Assert.True(TiaBitset.HasBit(bits, langId));

            // Copied output file with no matching repo source returns null safely.
            var orphanCopy = Path.Combine(outDir, "untracked.txt");
            File.WriteAllText(orphanCopy, "x");
            Assert.Null(runtime.TryMapToRepoRelative(orphanCopy));
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task AddingDriverSpecificSqlOverrideInvalidatesOnlyTestsTouchingBaseQuery()
    {
        var framework = new ImpactTestFramework();
        await using var scope = framework.ConfigureAwait(false);
        var cases = await RunnerFixtureHarness.DiscoverAsync(framework, typeof(SqlOverrideSampleSuite));
        var orderCase = Assert.Single(cases, static c => c.TestMethodName == nameof(SqlOverrideSampleSuite.ReadsOrderQuery));
        var shipmentCase = Assert.Single(cases, static c => c.TestMethodName == nameof(SqlOverrideSampleSuite.ReadsShipmentQuery));

        var filesByPath = new Dictionary<string, TiaFileRecord>(StringComparer.Ordinal)
        {
            ["database/queries/pgsql/find_order.sql"] = new(1, "database/queries/pgsql/find_order.sql", "H1", 10, 1),
            ["database/queries/pgsql/find_shipment.sql"] = new(2, "database/queries/pgsql/find_shipment.sql", "H2", 10, 1),
            ["app/Service.cs"] = new(3, "app/Service.cs", "H3", 10, 1),
        };
        var snapshot = new TiaStoreSnapshot(
            new Dictionary<string, string>(StringComparer.Ordinal),
            filesByPath,
            filesByPath.Values.ToDictionary(static f => f.Id),
            new Dictionary<string, TiaTestRecord>(StringComparer.Ordinal)
            {
                [orderCase.UniqueID] = new(1, orderCase.UniqueID, orderCase.TestCaseDisplayName, "SqlOverrideSampleSuite", TiaTestOutcome.Passed, TiaBitset.SetBit([], 1), false),
                [shipmentCase.UniqueID] = new(2, shipmentCase.UniqueID, shipmentCase.TestCaseDisplayName, "SqlOverrideSampleSuite", TiaTestOutcome.Passed, TiaBitset.SetBit([], 2), false),
            },
            new Dictionary<int, ulong[]>(),
            new Dictionary<int, IReadOnlyList<int>>(),
            new Dictionary<int, IReadOnlyList<int>>());

        var addedOverride = new TiaChangeSet(
            [],
            ["database/queries/sqlite/find_order.sql", "docs/notes.md"],
            [],
            UsedGit: false,
            GitHead: null,
            FullInvalidation: false,
            FullInvalidationReason: null,
            filesByPath);
        var options = RunnerOptions.From(new FakeCommandLineOptions(new Dictionary<string, string[]> { ["affected"] = [] }));

        var plan = TiaSelector.Select(cases, snapshot, addedOverride, options);
        Assert.Single(plan.LiveTests, orderCase);
        Assert.Equal(TiaTestOutcome.Passed, plan.ReplayedOutcomes[shipmentCase.UniqueID]);
    }

#pragma warning disable xUnit1000, CA1812 // Sample test class discovered explicitly by ImpactTestFramework without auto-running.
    private sealed class SqlOverrideSampleSuite
    {
        [Fact]
        public void ReadsOrderQuery() => Assert.True(true);

        [Fact]
        public void ReadsShipmentQuery() => Assert.True(true);
    }
#pragma warning restore xUnit1000, CA1812
}
