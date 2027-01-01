using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

public sealed class RunnerAutoWiringTests
{
    [Fact]
    public async Task AutoWiresMtpAndCustomFrameworkWithZeroBoilerplate()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var repoRoot = FindRepoRoot();
            var runnerDir = Path.Combine(repoRoot, "framework", "Testing.Runner");
            WriteFixtureProject(tempDir, runnerDir, xunitAot: false, includeFailingTest: false);

            var build = await RunDotnetAsync(tempDir, "build", "-v", "q");
            Assert.Equal(0, build.ExitCode);

            var runHelp = await RunDotnetAsync(tempDir, "run", "--no-build", "--", "--help");
            Assert.Equal(0, runHelp.ExitCode);
            AssertAllOptionsListed(runHelp.Output);

            var testHelp = await RunDotnetAsync(tempDir, "test", "--no-build", "--help");
            Assert.Equal(0, testHelp.ExitCode);
            AssertAllOptionsListed(testHelp.Output);

            var explain = await RunDotnetAsync(tempDir, "run", "--no-build", "--", "--tia-explain");
            Assert.Equal(0, explain.ExitCode);
            Assert.Contains("mode=explain", explain.Output, StringComparison.Ordinal);

            var overrideIgnore = await RunDotnetAsync(tempDir, "run", "--no-build", "--", "--tia-explain", "--ignore-exit-code", "9");
            Assert.Equal(8, overrideIgnore.ExitCode);

            var invalidShard = await RunDotnetAsync(tempDir, "run", "--no-build", "--", "--shard", "5/4");
            Assert.NotEqual(0, invalidShard.ExitCode);
            Assert.Contains("Invalid shard '5/4'", invalidShard.Output, StringComparison.Ordinal);

            var normal = await RunDotnetAsync(tempDir, "run", "--no-build");
            Assert.Equal(0, normal.ExitCode);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public async Task NeverMasksRealTestFailuresAndSkipsAutoRegistrationUnderAot()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var repoRoot = FindRepoRoot();
            var runnerDir = Path.Combine(repoRoot, "framework", "Testing.Runner");
            WriteFixtureProject(tempDir, runnerDir, xunitAot: false, includeFailingTest: true);

            var build = await RunDotnetAsync(tempDir, "build", "-v", "q");
            Assert.Equal(0, build.ExitCode);

            var failing = await RunDotnetAsync(tempDir, "run", "--no-build", "--", "--affected");
            Assert.Equal(2, failing.ExitCode);

            WriteFixtureProject(tempDir, runnerDir, xunitAot: true, includeFailingTest: false);
            var aotBuild = await RunDotnetAsync(tempDir, "build", "-v", "q", "--no-incremental");
            Assert.Equal(0, aotBuild.ExitCode);

            var generatedAttributes = Directory.GetFiles(Path.Combine(tempDir, "obj"), "*AssemblyAttributes*.cs", SearchOption.AllDirectories)
                .Concat(Directory.GetFiles(Path.Combine(tempDir, "obj"), "*AssemblyInfo*.cs", SearchOption.AllDirectories))
                .Select(File.ReadAllText);
            Assert.DoesNotContain(generatedAttributes, static content => content.Contains("ImpactTestFramework", StringComparison.Ordinal));
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    private static void AssertAllOptionsListed(string helpOutput)
    {
        string[] expected =
        [
            "--affected",
            "--tia",
            "--tia-base",
            "--tia-explain",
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

    private static void WriteFixtureProject(string directory, string runnerDir, bool xunitAot, bool includeFailingTest)
    {
        File.WriteAllText(
            Path.Combine(directory, "global.json"),
            """
            {
              "test": {
                "runner": "Microsoft.Testing.Platform"
              }
            }
            """);

        var aotTag = xunitAot ? "    <XunitTestProjectAOT>true</XunitTestProjectAOT>\n" : string.Empty;
        var xunitVersion = typeof(FactAttribute).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "4.0.4";
        File.WriteAllText(
            Path.Combine(directory, "Fixture.Tests.csproj"),
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                <Project>
                  <Import Project="Sdk.props" Sdk="Microsoft.NET.Sdk" />
                  <Import Project="{Path.Combine(runnerDir, "buildTransitive", "Larasharp.Testing.Runner.props")}" />
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net11.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                    <RestorePackagesWithLockFile>false</RestorePackagesWithLockFile>
                {aotTag}  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="xunit.v3" Version="{xunitVersion}" />
                    <ProjectReference Include="{Path.Combine(runnerDir, "Larasharp.Testing.Runner.csproj")}" />
                  </ItemGroup>
                  <Import Project="Sdk.targets" Sdk="Microsoft.NET.Sdk" />
                  <Import Project="{Path.Combine(runnerDir, "buildTransitive", "Larasharp.Testing.Runner.targets")}" />
                </Project>
                """));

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

    private static async Task<(int ExitCode, string Output)> RunDotnetAsync(string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in arguments)
            startInfo.ArgumentList.Add(arg);
        startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        startInfo.Environment["TESTINGPLATFORM_TELEMETRY_OPTOUT"] = "1";
        startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        startInfo.Environment["DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER"] = "1";

        using var process = System.Diagnostics.Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start dotnet process.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        var builder = new StringBuilder();
        builder.Append(await stdoutTask.ConfigureAwait(false));
        builder.Append(await stderrTask.ConfigureAwait(false));
        return (process.ExitCode, builder.ToString());
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Larasharp.slnx")))
                return current.FullName;
            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Larasharp.slnx.");
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "larasharp-runner-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
