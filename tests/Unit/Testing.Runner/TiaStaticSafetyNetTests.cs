using Larasharp.Framework.Testing.Runner;
using Larasharp.Framework.Testing.Runner.Tia;
using Larasharp.Framework.Testing.Runner.Xunit;
using Xunit;
using Xunit.v3;

namespace Larasharp.Tests.Unit.Testing.Runner;

public sealed class TiaStaticSafetyNetTests
{
    [Fact]
    public void StaticAnalyzerExtractsConstEnumAttributePartialStructAndRecordSymbols()
    {
        Assert.Same(TiaStaticSymbols.Empty, TiaStaticAnalyzer.AnalyzeSource("   "));

        var source =
            """
            using System;
            namespace Sample;

            [MyTag]
            [Custom.NestedTag]
            public sealed class MyTagAttribute : Attribute { }

            public sealed class CustomAttr : CustomAttribute { }

            public static class BillingConstants
            {
                public const int TaxRate = 10;
            }

            public enum OrderStatus { Pending = 0, Paid = 1 }

            public readonly partial struct Money { public decimal Amount { get; init; } }
            public partial record InvoiceDto(int Id);
            public partial interface IMarker { }
            public partial class OrderService { public int Value() => BillingConstants.TaxRate + (int)OrderStatus.Paid; }
            """;

        var symbols = TiaStaticAnalyzer.AnalyzeSource(source);
        Assert.Contains("TaxRate", symbols.DeclaredSymbols);
        Assert.Contains("BillingConstants", symbols.DeclaredSymbols);
        Assert.Contains("OrderStatus", symbols.DeclaredSymbols);
        Assert.Contains("Pending", symbols.DeclaredSymbols);
        Assert.Contains("Paid", symbols.DeclaredSymbols);
        Assert.Contains("MyTagAttribute", symbols.DeclaredSymbols);
        Assert.Contains("MyTag", symbols.DeclaredSymbols);
        Assert.Contains("CustomAttr", symbols.DeclaredSymbols);
        Assert.Contains("Money", symbols.DeclaredSymbols);
        Assert.Contains("InvoiceDto", symbols.DeclaredSymbols);
        Assert.Contains("IMarker", symbols.DeclaredSymbols);
        Assert.Contains("OrderService", symbols.DeclaredSymbols);

        Assert.Contains("Money", symbols.ReferencedSymbols);
        Assert.Contains("InvoiceDto", symbols.ReferencedSymbols);
        Assert.Contains("IMarker", symbols.ReferencedSymbols);
        Assert.Contains("OrderService", symbols.ReferencedSymbols);
        Assert.Contains("MyTag", symbols.ReferencedSymbols);
        Assert.Contains("MyTagAttribute", symbols.ReferencedSymbols);
        Assert.Contains("NestedTag", symbols.ReferencedSymbols);
        Assert.Contains("NestedTagAttribute", symbols.ReferencedSymbols);
    }

    [Fact]
    public void NewFileClassifierDistinguishesNewTestsFromControllersMiddlewareProvidersHostedServicesAndRoutes()
    {
        Assert.Null(TiaNewFileClassifier.ClassifySource(""));
        Assert.Null(TiaNewFileClassifier.ClassifySource("namespace Sample; public static class PureMath { public static int Add(int a, int b) => a + b; }"));
        Assert.Null(TiaNewFileClassifier.ClassifySource("using Xunit; public sealed class OrderControllerTests { [Fact] public void Works() { } }"));

        Assert.Equal("controller", TiaNewFileClassifier.ClassifySource("[ApiController] public sealed class OrdersEndpoint { }"));
        Assert.Equal("controller", TiaNewFileClassifier.ClassifySource("public sealed class OrdersApi : Microsoft.AspNetCore.Mvc.ControllerBase { }"));
        Assert.Equal("controller", TiaNewFileClassifier.ClassifySource("public sealed class OrdersAliasApi : global::Controller { }"));
        Assert.Equal("controller", TiaNewFileClassifier.ClassifySource("public sealed class OrdersController { }"));
        Assert.Null(TiaNewFileClassifier.ClassifySource("public sealed class GenericThing : IEnumerable<int> { public void Other(int x) { } }"));
        Assert.Equal("middleware", TiaNewFileClassifier.ClassifySource("public sealed class AuthGate : IMiddleware { }"));
        Assert.Equal("middleware", TiaNewFileClassifier.ClassifySource("public sealed class AuditMiddleware { }"));
        Assert.Equal("middleware", TiaNewFileClassifier.ClassifySource("public sealed class CustomStep { public Task Invoke(HttpContext ctx) => Task.CompletedTask; }"));
        Assert.Equal("middleware", TiaNewFileClassifier.ClassifySource("public sealed class CustomAsyncStep { public Task InvokeAsync(HttpContext ctx) => Task.CompletedTask; }"));
        Assert.Equal("DI service provider", TiaNewFileClassifier.ClassifySource("public sealed class AppModule : IServiceProviderModule { }"));
        Assert.Equal("DI service provider", TiaNewFileClassifier.ClassifySource("public sealed class BillingServiceProvider { }"));
        Assert.Equal("hosted service", TiaNewFileClassifier.ClassifySource("public sealed class CleanupWorker : BackgroundService { }"));
        Assert.Equal("hosted service", TiaNewFileClassifier.ClassifySource("public sealed class Poller : IHostedService { }"));
        Assert.Equal("route registration", TiaNewFileClassifier.ClassifySource("public static class Routes { public static void Wire(dynamic app) => app.MapGet(\"/hi\", () => \"ok\"); }"));
        Assert.Equal("route registration", TiaNewFileClassifier.ClassifySource("public static class DirectRoute { public static void Wire() => MapPost(\"/hi\", () => \"ok\"); }"));

        using var workspace = RunnerFixtureHarness.CreateAppTestWorkspace();
        File.WriteAllText(Path.Combine(workspace.Root, "Notes.txt"), "text");
        File.WriteAllText(Path.Combine(workspace.Root, "Helper.cs"), "public static class Helper { }");
        var (noneTriggered, noneReason) = TiaNewFileClassifier.ClassifyAddedFiles(workspace.Root, ["Notes.txt", "Missing.cs", "Helper.cs"]);
        Assert.False(noneTriggered);
        Assert.Null(noneReason);

        File.WriteAllText(Path.Combine(workspace.Root, "BillingController.cs"), "public sealed class BillingController { }");
        var (triggered, reason) = TiaNewFileClassifier.ClassifyAddedFiles(workspace.Root, ["Notes.txt", "BillingController.cs"]);
        Assert.True(triggered);
        Assert.Contains("BillingController.cs", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void StaticIndexUpdatesIncrementallyOnlyForChangedCSharpFilesAndRebuildsEdges()
    {
        using var workspace = RunnerFixtureHarness.CreateAppTestWorkspace();
        var tempRoot = workspace.Root;
        File.WriteAllText(Path.Combine(workspace.AppDir, "Constants.cs"), "public static class Constants { public const int Rate = 5; }");
        File.WriteAllText(Path.Combine(workspace.AppDir, "Consumer.cs"), "public static class Consumer { public static int Calc(int x) => x * Constants.Rate; }");
        File.WriteAllText(Path.Combine(workspace.AppDir, "PartialA.cs"), "public partial class Model { public int A { get; set; } }");
        File.WriteAllText(Path.Combine(workspace.AppDir, "PartialB.cs"), "public partial class Model { public int B { get; set; } }");
        File.WriteAllText(Path.Combine(workspace.AppDir, "Unrelated.cs"), "public static class Unrelated { public static int Zero() => 0; }");

        var store = new TiaStore(tempRoot);
        int constId = 0, consumerId = 0, partAId = 0, partBId = 0;
        var reparsedFirst = 0;
        store.Commit(writer =>
        {
            constId = writer.UpsertFile("app/Constants.cs", "H1", 10, 1);
            consumerId = writer.UpsertFile("app/Consumer.cs", "H2", 10, 1);
            partAId = writer.UpsertFile("app/PartialA.cs", "H3", 10, 1);
            partBId = writer.UpsertFile("app/PartialB.cs", "H4", 10, 1);
            _ = writer.UpsertFile("app/Unrelated.cs", "H5", 10, 1);
            reparsedFirst = TiaStaticIndex.SyncIncremental(tempRoot, writer, TiaStoreSnapshot.Empty, null);
        });

        Assert.Equal(5, reparsedFirst);
        var snap1 = store.LoadSnapshot();
        Assert.Contains(consumerId, snap1.StaticEdges[constId]);
        Assert.Contains(partBId, snap1.StaticEdges[partAId]);
        Assert.Contains(partAId, snap1.StaticEdges[partBId]);
        Assert.False(snap1.StaticEdges.ContainsKey(snap1.FilesByPath["app/Unrelated.cs"].Id));

        // Second sync with zero changed .cs files reparses 0 files!
        var reparsedSecond = -1;
        store.Commit(writer =>
        {
            reparsedSecond = TiaStaticIndex.SyncIncremental(tempRoot, writer, snap1, new HashSet<string>(StringComparer.Ordinal));
        }, rebuildDependents: false);
        Assert.Equal(0, reparsedSecond);

        // Third sync with 1 changed .cs file reparses ONLY that 1 file!
        var reparsedThird = -1;
        store.Commit(writer =>
        {
            reparsedThird = TiaStaticIndex.SyncIncremental(
                tempRoot,
                writer,
                snap1,
                new HashSet<string>(StringComparer.Ordinal) { "app/Constants.cs" });
        }, rebuildDependents: false);
        Assert.Equal(1, reparsedThird);

        // Deleting a file removes its symbol record cleanly, and a missing file on disk yields Empty safely.
        store.Commit(writer =>
        {
            writer.DeleteFile("app/PartialB.cs");
            _ = writer.UpsertFile("app/Ghost.cs", "H6", 10, 1);
            _ = TiaStaticIndex.SyncIncremental(tempRoot, writer, snap1, new HashSet<string>(StringComparer.Ordinal));
        }, rebuildDependents: false);
        var snapAfterDelete = store.LoadSnapshot();
        Assert.False(snapAfterDelete.SymbolsByFileId.ContainsKey(partBId));
        Assert.Empty(snapAfterDelete.SymbolsByFileId[snapAfterDelete.FilesByPath["app/Ghost.cs"].Id].DeclaredSymbols);
    }

    [Fact]
    public async Task VerifySinkReportsPassForPredictedFailuresAndFailWithDiagnosticsForMissedFailures()
    {
        var (predictedCase, missedCase) = await RunnerFixtureHarness.DiscoverPairAsync(
            typeof(VerifySampleSuite),
            nameof(VerifySampleSuite.SelectedTest),
            nameof(VerifySampleSuite.UnselectedTest));

        var plan = new TiaSelectionPlan(
            [
                new TiaTestSelection(predictedCase, TiaTestDecision.Live, TiaSelectionReason.ImpactedByFile, "impacted by app/A.cs"),
                new TiaTestSelection(missedCase, TiaTestDecision.ReplayPassed, TiaSelectionReason.CachedPassed, "unchanged cached pass"),
            ],
            isFullRun: false,
            fullRunReason: null,
            changedFileCount: 1);

        var sinkPass = new TiaVerifySink(RunnerFixtureHarness.NullSink(), plan);
        Assert.True(sinkPass.OnMessage(new DiagnosticMessage { Message = "info" }));
        sinkPass.OnMessage(CreateFailure(predictedCase));
        Assert.Empty(sinkPass.MissedFailures);
        var passLines = sinkPass.FormatReport(["app/A.cs"]);
        Assert.Contains("PASS", passLines[0], StringComparison.Ordinal);

        var sinkFail = new TiaVerifySink(RunnerFixtureHarness.NullSink(), plan);
        sinkFail.OnMessage(CreateFailure(missedCase));
        sinkFail.OnMessage(CreateFailure(missedCase, overrideUniqueId: "unknown-id"));
        Assert.Equal(2, sinkFail.MissedFailures.Count);
        var failLines = sinkFail.FormatReport(["app/A.cs"]);
        Assert.Contains("FAIL", failLines[0], StringComparison.Ordinal);
        Assert.Contains(failLines, static l => l.Contains("UnselectedTest", StringComparison.Ordinal));
        Assert.Contains(failLines, static l => l.Contains("unknown-id", StringComparison.Ordinal));
        Assert.Contains(failLines, static l => l.Contains("app/A.cs", StringComparison.Ordinal));

        var emptyChangedFailLines = sinkFail.FormatReport([]);
        Assert.Contains(emptyChangedFailLines, static l => l.Contains("(none)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecutorVerifyModeRunsFullSuiteLiveAndSupportsExplainDryRun()
    {
        var framework = new ImpactTestFramework();
        await using var scope = framework.ConfigureAwait(false);
        var cases = await RunnerFixtureHarness.DiscoverAsync(framework, typeof(VerifySampleSuite));
        var executor = (ImpactTestFrameworkExecutor)framework.GetExecutor(typeof(VerifySampleSuite).Assembly);
        using var workspace = RunnerFixtureHarness.CreateAppTestWorkspace();
        var cacheDir = Path.Combine(workspace.Root, "tia-cache");

        var verifySummary = await RunnerFixtureHarness.RunWithOptionsAsync(
            executor,
            cases,
            new Dictionary<string, string[]>
            {
                ["tia-verify"] = [],
                ["tia-cache-dir"] = [cacheDir],
            });
        Assert.Contains(verifySummary, static l => l.Contains("Larasharp TIA verify: PASS", StringComparison.Ordinal));

        var explainSummary = await RunnerFixtureHarness.RunWithOptionsAsync(
            executor,
            cases,
            new Dictionary<string, string[]>
            {
                ["tia-verify"] = [],
                ["tia-explain"] = [],
                ["tia-cache-dir"] = [cacheDir],
            });
        Assert.Contains(explainSummary, static l => l.Contains("Larasharp TIA:", StringComparison.Ordinal));
    }

    private static TestFailed CreateFailure(IXunitTestCase testCase, string? overrideUniqueId = null) =>
        new()
        {
            AssemblyUniqueID = "asm",
            Cause = Xunit.Sdk.FailureCause.Assertion,
            ExceptionParentIndices = [-1],
            ExceptionTypes = ["System.Exception"],
            ExecutionTime = 0.01m,
            FinishTime = DateTimeOffset.UtcNow,
            Messages = ["boom"],
            Output = string.Empty,
            StackTraces = [""],
            TestCaseUniqueID = overrideUniqueId ?? testCase.UniqueID,
            TestClassUniqueID = testCase.TestClass.UniqueID,
            TestCollectionUniqueID = testCase.TestCollection.UniqueID,
            TestMethodUniqueID = testCase.TestMethod.UniqueID,
            TestUniqueID = "t1",
            Warnings = null,
        };

#pragma warning disable xUnit1000, CA1812 // Sample suite discovered explicitly without auto-running.
    private sealed class VerifySampleSuite
    {
        [Fact]
        public void SelectedTest() => Assert.True(true);

        [Fact]
        public void UnselectedTest() => Assert.True(true);
    }
#pragma warning restore xUnit1000, CA1812
}
