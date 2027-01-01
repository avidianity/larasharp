using Larasharp.Framework.Testing.Runner.Tia;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerFixture")]
public sealed class TiaStaticAndVerifyEndToEndTests
{
    [Fact]
    public async Task StaticSafetyNetPropagatesConstEnumPartialAndNewFilesAndVerifyCatchesMissedFailures()
    {
        using var workspace = RunnerFixtureHarness.CreateAppTestWorkspace();
        var externalDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            var externalGateFile = Path.Combine(externalDir, "external-gate.txt");
            await File.WriteAllTextAsync(externalGateFile, "ok", TestContext.Current.CancellationToken);

            var appProj = workspace.WriteClassLibraryProject("SampleStatic");
            WriteAppSources(workspace.AppDir, taxRate: 10, paidValue: 1, partialBonus: 5);
            WriteTestSources(workspace.TestDir, appProj, workspace.MarkerDir, externalGateFile);

            var build = await workspace.BuildAsync();
            Assert.True(build.ExitCode == 0, build.Output);

            // 1. Cold full run populates hit-maps and Roslyn static_file_symbols/static_edges.
            var cold = await workspace.RunTestsAsync();
            Assert.True(cold.ExitCode == 0, cold.Output);

            var snap = new TiaStore(workspace.Root).LoadSnapshot();
            var constId = snap.FilesByPath["app/BillingConstants.cs"].Id;
            var enumId = snap.FilesByPath["app/OrderStatus.cs"].Id;
            var serviceId = snap.FilesByPath["app/BillingService.cs"].Id;
            Assert.Contains(serviceId, snap.StaticEdges[constId]);
            Assert.Contains(serviceId, snap.StaticEdges[enumId]);

            // 2. Edit compile-time-folded const -> ONLY BillingTests runs; ShippingTests replays!
            WriteAppSources(workspace.AppDir, taxRate: 10, paidValue: 1, partialBonus: 5, constComment: "// edited const");
            await AssertOnlyBillingRunsAsync(workspace);

            // 3. Edit enum file -> ONLY BillingTests runs; ShippingTests replays!
            WriteAppSources(workspace.AppDir, taxRate: 10, paidValue: 1, partialBonus: 5, constComment: "// edited const", enumComment: "// edited enum");
            await AssertOnlyBillingRunsAsync(workspace);

            // 4. Edit partial struct/record file -> ONLY BillingTests runs; ShippingTests replays!
            WriteAppSources(workspace.AppDir, taxRate: 10, paidValue: 1, partialBonus: 5, constComment: "// edited const", enumComment: "// edited enum", partialComment: "// edited partial");
            await AssertOnlyBillingRunsAsync(workspace);

            // 5. Add a NEW test file -> ONLY the new uncached test runs (no full invalidation)!
            workspace.ClearMarkers();
            await File.WriteAllTextAsync(
                Path.Combine(workspace.TestDir, "ExtraTests.cs"),
                "using Xunit; public sealed class ExtraTests { [Fact] public void NewTestWorks() => Assert.True(true); }\n",
                TestContext.Current.CancellationToken);
            var buildNewTest = await workspace.BuildAsync(noRestore: true);
            Assert.True(buildNewTest.ExitCode == 0, buildNewTest.Output);
            var afterNewTest = await workspace.RunTestsAsync(runnerArgs: ["--affected"]);
            Assert.True(afterNewTest.ExitCode == 0, afterNewTest.Output);
            Assert.Contains("Larasharp TIA: executed 1, replayed 2 passed, total 3", afterNewTest.Output, StringComparison.Ordinal);

            // 6. Add a NEW controller -> triggers safe FULL invalidation (all 3 tests run live)!
            workspace.ClearMarkers();
            await File.WriteAllTextAsync(
                Path.Combine(workspace.AppDir, "ReportsController.cs"),
                "namespace SampleStatic; public sealed class ReportsController { public string Index() => \"ok\"; }\n",
                TestContext.Current.CancellationToken);
            var buildCtrl = await workspace.BuildAsync(noRestore: true);
            Assert.True(buildCtrl.ExitCode == 0, buildCtrl.Output);
            var afterCtrl = await workspace.RunTestsAsync(runnerArgs: ["--affected"]);
            Assert.True(afterCtrl.ExitCode == 0, afterCtrl.Output);
            Assert.Contains("Larasharp TIA: executed 3, replayed 0 passed, total 3", afterCtrl.Output, StringComparison.Ordinal);

            // 7. --tia-verify passes when no unselected test fails.
            var verifyPass = await workspace.RunTestsAsync(runnerArgs: ["--tia-verify"]);
            Assert.True(verifyPass.ExitCode == 0, verifyPass.Output);
            Assert.Contains("Larasharp TIA verify: PASS", verifyPass.Output, StringComparison.Ordinal);

            // 8. Flip external out-of-repo gate so ShippingTests fails while TIA predicts 0 changes -> --tia-verify exits non-zero with FAIL diagnostics!
            await File.WriteAllTextAsync(externalGateFile, "fail", TestContext.Current.CancellationToken);
            var verifyFail = await workspace.RunTestsAsync(runnerArgs: ["--tia-verify"]);
            Assert.NotEqual(0, verifyFail.ExitCode);
            Assert.Contains("Larasharp TIA verify: FAIL - TIA missed 1 failing test(s)", verifyFail.Output, StringComparison.Ordinal);
            Assert.Contains("ShippingWorks", verifyFail.Output, StringComparison.Ordinal);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(externalDir);
        }
    }

    private static Task AssertOnlyBillingRunsAsync(RunnerFixtureHarness.AppTestWorkspace workspace) =>
        workspace.AssertAffectedRunAsync(
            rebuild: true,
            "Larasharp TIA: executed 1, replayed 1 passed, total 2",
            "billing-ran.txt",
            "shipping-ran.txt");

    private static void WriteAppSources(
        string appDir,
        int taxRate,
        int paidValue,
        int partialBonus,
        string constComment = "",
        string enumComment = "",
        string partialComment = "")
    {
        File.WriteAllText(
            Path.Combine(appDir, "BillingConstants.cs"),
            $"namespace SampleStatic; {constComment}\npublic static class BillingConstants {{ public const int TaxRate = {taxRate}; }}\n");

        File.WriteAllText(
            Path.Combine(appDir, "OrderStatus.cs"),
            $"namespace SampleStatic; {enumComment}\npublic enum OrderStatus {{ Pending = 0, Paid = {paidValue} }}\n");

        File.WriteAllText(
            Path.Combine(appDir, "InvoiceModel.cs"),
            "namespace SampleStatic; public readonly partial record struct InvoiceModel(int BaseAmount);\n");

        File.WriteAllText(
            Path.Combine(appDir, "InvoiceModel.Extra.cs"),
            $"namespace SampleStatic; {partialComment}\npublic readonly partial record struct InvoiceModel {{ public int Bonus => {partialBonus}; }}\n");

        File.WriteAllText(
            Path.Combine(appDir, "BillingService.cs"),
            """
            namespace SampleStatic;
            public static class BillingService
            {
                public static int Total(int amount)
                {
                    var model = new InvoiceModel(amount);
                    return model.BaseAmount + BillingConstants.TaxRate + (int)OrderStatus.Paid;
                }
            }
            """);

        File.WriteAllText(
            Path.Combine(appDir, "ShippingService.cs"),
            "namespace SampleStatic; public static class ShippingService { public static int Weight(int n) => n * 2; }\n");
    }

    private static void WriteTestSources(string testDir, string appProj, string markerDir, string externalGateFile)
    {
        RunnerFixtureHarness.WriteProject(testDir, extraProjectReference: appProj);
        var escapedMarkers = markerDir.Replace("\\", "\\\\", StringComparison.Ordinal);
        var escapedGate = externalGateFile.Replace("\\", "\\\\", StringComparison.Ordinal);

        File.WriteAllText(
            Path.Combine(testDir, "DomainTests.cs"),
            $$"""
            using SampleStatic;
            using Xunit;

            public sealed class BillingTests
            {
                [Fact]
                public void BillingWorks()
                {
                    File.WriteAllText("{{escapedMarkers}}/billing-ran.txt", "1");
                    Assert.Equal(21, BillingService.Total(10));
                }
            }

            public sealed class ShippingTests
            {
                [Fact]
                public void ShippingWorks()
                {
                    File.WriteAllText("{{escapedMarkers}}/shipping-ran.txt", "1");
                    Assert.Equal("ok", File.ReadAllText("{{escapedGate}}"));
                    Assert.Equal(20, ShippingService.Weight(10));
                }
            }
            """);
    }
}
