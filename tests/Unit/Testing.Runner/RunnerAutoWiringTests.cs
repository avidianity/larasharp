using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerFixture")]
public sealed class RunnerAutoWiringTests
{
    [Fact]
    public async Task AutoWiresMtpAndCustomFrameworkWithZeroBoilerplate()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            RunnerFixtureHarness.WriteProject(tempDir);
            WriteSampleTest(tempDir, includeFailingTest: false);

            var build = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "build", "-v", "q");
            Assert.Equal(0, build.ExitCode);

            var runHelp = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "run", "--no-build", "--", "--help");
            Assert.Equal(0, runHelp.ExitCode);
            AssertAllOptionsListed(runHelp.Output);

            var testHelp = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "test", "--no-build", "--help");
            Assert.Equal(0, testHelp.ExitCode);
            AssertAllOptionsListed(testHelp.Output);

            var explain = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "run", "--no-build", "--", "--tia-explain");
            Assert.Equal(0, explain.ExitCode);
            Assert.Contains("mode=explain", explain.Output, StringComparison.Ordinal);

            var dryRun = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "run", "--no-build", "--", "--dry-run");
            Assert.Equal(0, dryRun.ExitCode);
            Assert.Contains("mode=explain", dryRun.Output, StringComparison.Ordinal);

            var overrideIgnore = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "run", "--no-build", "--", "--tia-explain", "--ignore-exit-code", "9");
            Assert.Equal(8, overrideIgnore.ExitCode);

            var invalidShard = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "run", "--no-build", "--", "--shard", "5/4");
            Assert.NotEqual(0, invalidShard.ExitCode);
            Assert.Contains("Invalid shard '5/4'", invalidShard.Output, StringComparison.Ordinal);

            var normal = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "run", "--no-build");
            Assert.Equal(0, normal.ExitCode);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task NeverMasksRealTestFailuresAndSkipsAutoRegistrationUnderAot()
    {
        var tempDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            RunnerFixtureHarness.WriteProject(tempDir);
            WriteSampleTest(tempDir, includeFailingTest: true);

            var build = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "build", "-v", "q");
            Assert.Equal(0, build.ExitCode);

            var failing = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "run", "--no-build", "--", "--affected");
            Assert.Equal(2, failing.ExitCode);

            RunnerFixtureHarness.WriteProject(tempDir, xunitAot: true);
            WriteSampleTest(tempDir, includeFailingTest: false);
            var aotBuild = await RunnerFixtureHarness.RunDotnetAsync(tempDir, "build", "-v", "q", "--no-incremental");
            Assert.Equal(0, aotBuild.ExitCode);

            var generatedAttributes = Directory.GetFiles(Path.Combine(tempDir, "obj"), "*AssemblyAttributes*.cs", SearchOption.AllDirectories)
                .Concat(Directory.GetFiles(Path.Combine(tempDir, "obj"), "*AssemblyInfo*.cs", SearchOption.AllDirectories))
                .Select(File.ReadAllText);
            Assert.DoesNotContain(generatedAttributes, static content => content.Contains("ImpactTestFramework", StringComparison.Ordinal));
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(tempDir);
        }
    }

    private static void WriteSampleTest(string directory, bool includeFailingTest)
    {
        var assertion = includeFailingTest ? "Assert.Fail(\"boom\");" : "Assert.True(true);";
        File.WriteAllText(
            Path.Combine(directory, "SampleTests.cs"),
            $$"""
            using Xunit;

            public sealed class SampleTests
            {
                [Fact]
                public void Runs() => {{assertion}}
            }
            """);
    }

    private static void AssertAllOptionsListed(string helpOutput)
    {
        string[] expected =
        [
            "--affected",
            "--tia",
            "--tia-base",
            "--tia-explain",
            "--dry-run",
            "--tia-reset",
            "--tia-verify",
            "--tia-allow-ci",
            "--tia-cache-dir",
            "--no-cache",
            "--shard",
            "--shard-granularity",
            "--timings-in",
            "--timings-out",
            "--merge-timings",
        ];

        foreach (var option in expected)
            Assert.Contains(option, helpOutput, StringComparison.Ordinal);
    }
}
