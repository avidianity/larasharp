using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using Larasharp.Framework.Testing.Runner;
using Larasharp.Framework.Testing.Runner.Cli;
using Larasharp.Framework.Testing.Runner.Mtp;
using Larasharp.Framework.Testing.Runner.Xunit;
using Xunit;
using Xunit.Sdk;
using Xunit.v3;

namespace Larasharp.Tests.Unit.Testing.Runner;

internal static class RunnerFixtureHarness
{
    internal static async Task<IReadOnlyList<IXunitTestCase>> DiscoverAsync(ImpactTestFramework framework, params Type[] types)
    {
        var discoverer = framework.GetDiscoverer(types[0].Assembly);
        var discovered = new List<IXunitTestCase>();
        await discoverer.Find(
            testCase =>
            {
                if (testCase is IXunitTestCase xunitCase)
                    discovered.Add(xunitCase);
                return new ValueTask<bool>(true);
            },
            EmptyDiscoveryOptions(),
            types: types).ConfigureAwait(false);
        return discovered;
    }

    internal static async Task<(IXunitTestCase First, IXunitTestCase Second)> DiscoverPairAsync(
        Type suiteType,
        string firstMethodName,
        string secondMethodName)
    {
        var framework = new ImpactTestFramework();
        await using var scope = framework.ConfigureAwait(false);
        var cases = await DiscoverAsync(framework, suiteType).ConfigureAwait(false);
        var first = Assert.Single(cases, tc => tc.TestMethodName == firstMethodName);
        var second = Assert.Single(cases, tc => tc.TestMethodName == secondMethodName);
        return (first, second);
    }

    internal static async Task<string[]> RunWithOptionsAsync(
        ImpactTestFrameworkExecutor executor,
        IReadOnlyCollection<IXunitTestCase> cases,
        Dictionary<string, string[]> cliOptions)
    {
        var context = new ImpactSessionContext(RunnerOptions.From(new FakeCommandLineOptions(cliOptions)));
        ImpactSessionContext.SetCurrent(context);
        try
        {
            await executor.RunTestCases(cases, new NullMessageSink(), new EmptyFrameworkOptions(), CancellationToken.None).ConfigureAwait(false);
            return context.SnapshotSummary();
        }
        finally
        {
            ImpactSessionContext.SetCurrent(null);
        }
    }

    internal static ITestFrameworkDiscoveryOptions EmptyDiscoveryOptions()
    {
        var options = new EmptyFrameworkOptions();
        options.SetPreEnumerateTheories(true);
        return options;
    }

    internal static ITestFrameworkExecutionOptions EmptyExecutionOptions() => new EmptyFrameworkOptions();

    internal static IMessageSink NullSink() => new NullMessageSink();

    internal static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "larasharp-runner-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(path);
        return path;
    }

    internal static async Task<BuiltGitFixture> CreateBuiltGitProjectAsync(
        string relativeSubdir,
        Action<string> writeSources)
    {
        var tempRoot = CreateTempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, ".git"));
            var projectDir = Path.Combine(tempRoot, relativeSubdir);
            Directory.CreateDirectory(projectDir);
            WriteProject(projectDir);
            writeSources(projectDir);

            var build = await RunDotnetAsync(projectDir, "build", "-v", "q").ConfigureAwait(false);
            Assert.True(build.ExitCode == 0, build.Output);
            return new BuiltGitFixture(tempRoot, projectDir);
        }
        catch
        {
            TryDeleteDirectory(tempRoot);
            throw;
        }
    }

    internal static AppTestWorkspace CreateAppTestWorkspace() => new();

    internal sealed class AppTestWorkspace : IDisposable
    {
        internal AppTestWorkspace()
        {
            Root = CreateTempDirectory();
            MarkerDir = CreateTempDirectory();
            Directory.CreateDirectory(Path.Combine(Root, ".git"));
            AppDir = Path.Combine(Root, "app");
            TestDir = Path.Combine(Root, "tests");
            Directory.CreateDirectory(AppDir);
            Directory.CreateDirectory(TestDir);
        }

        internal string Root { get; }

        internal string AppDir { get; }

        internal string TestDir { get; }

        internal string MarkerDir { get; }

        internal void ClearMarkers()
        {
            foreach (var file in Directory.EnumerateFiles(MarkerDir))
                File.Delete(file);
        }

        internal Task<(int ExitCode, string Output)> BuildAsync(
            IReadOnlyDictionary<string, string?>? environment = null,
            bool noRestore = false) =>
            noRestore
                ? RunDotnetAsync(TestDir, environment ?? NoCiEnvironment, "build", "-c", "Debug", "--no-restore", "-v", "q")
                : RunDotnetAsync(TestDir, environment ?? NoCiEnvironment, "build", "-c", "Debug", "-v", "q");

        internal Task<(int ExitCode, string Output)> RunTestsAsync(
            IReadOnlyDictionary<string, string?>? environment = null,
            params string[] runnerArgs)
        {
            var args = runnerArgs.Length == 0
                ? new[] { "run", "-c", "Debug", "--no-build" }
                : ["run", "-c", "Debug", "--no-build", "--", .. runnerArgs];
            return RunDotnetAsync(TestDir, environment ?? NoCiEnvironment, args);
        }

        internal async Task AssertAffectedRunAsync(
            bool rebuild,
            string expectedSummary,
            string expectedRanMarker,
            string expectedSkippedMarker)
        {
            ClearMarkers();
            if (rebuild)
            {
                var build = await BuildAsync(noRestore: true).ConfigureAwait(false);
                Assert.True(build.ExitCode == 0, build.Output);
            }

            var run = await RunTestsAsync(runnerArgs: ["--affected"]).ConfigureAwait(false);
            Assert.True(run.ExitCode == 0, run.Output);
            Assert.Contains(expectedSummary, run.Output, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(MarkerDir, expectedRanMarker)));
            Assert.False(File.Exists(Path.Combine(MarkerDir, expectedSkippedMarker)));
        }

        internal string WriteClassLibraryProject(string name, string extraItemGroup = "")
        {
            var path = Path.Combine(AppDir, name + ".csproj");
            File.WriteAllText(
                path,
                $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                    <RestorePackagesWithLockFile>false</RestorePackagesWithLockFile>
                  </PropertyGroup>
                {extraItemGroup}</Project>
                """);
            return path;
        }

        public void Dispose()
        {
            TryDeleteDirectory(Root);
            TryDeleteDirectory(MarkerDir);
        }
    }

    internal sealed class BuiltGitFixture(string rootDirectory, string projectDirectory) : IDisposable
    {
        internal string RootDirectory { get; } = rootDirectory;

        internal string ProjectDirectory { get; } = projectDirectory;

        public void Dispose() => TryDeleteDirectory(RootDirectory);
    }

    internal static void WriteProject(string directory, bool xunitAot = false, string? extraProjectReference = null)
    {
        var repoRoot = FindRepoRoot();
        var runnerDir = Path.Combine(repoRoot, "framework", "Testing.Runner");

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
        var extraRefTag = string.IsNullOrWhiteSpace(extraProjectReference)
            ? string.Empty
            : $"    <ProjectReference Include=\"{extraProjectReference}\" />\n";
        var xunitVersion = typeof(FactAttribute).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion?.Split('+')[0] ?? "4.0.4";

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
                {extraRefTag}  </ItemGroup>
                  <Import Project="Sdk.targets" Sdk="Microsoft.NET.Sdk" />
                  <Import Project="{Path.Combine(runnerDir, "buildTransitive", "Larasharp.Testing.Runner.targets")}" />
                </Project>
                """));
    }

    internal static IReadOnlyDictionary<string, string?> NoCiEnvironment { get; } =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["CI"] = null,
            ["GITHUB_ACTIONS"] = null,
            ["TF_BUILD"] = null,
            ["GITLAB_CI"] = null,
            ["BUILDKITE"] = null,
            ["CIRCLECI"] = null,
            ["JENKINS_URL"] = null,
        };

    internal static Task<(int ExitCode, string Output)> RunDotnetAsync(string workingDirectory, params string[] arguments) =>
        RunDotnetAsync(workingDirectory, environment: null, arguments);

    internal static async Task<(int ExitCode, string Output)> RunDotnetAsync(
        string workingDirectory,
        IReadOnlyDictionary<string, string?>? environment,
        params string[] arguments)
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
        if (environment is not null)
        {
            foreach (var (key, value) in environment)
            {
                if (value is null)
                    startInfo.Environment.Remove(key);
                else
                    startInfo.Environment[key] = value;
            }
        }

        using var process = System.Diagnostics.Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start dotnet process.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        var builder = new StringBuilder();
        builder.Append(await stdoutTask.ConfigureAwait(false));
        builder.Append(await stderrTask.ConfigureAwait(false));
        return (process.ExitCode, builder.ToString());
    }

    internal static void TryDeleteDirectory(string path)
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

    private sealed class NullMessageSink : IMessageSink
    {
        public bool OnMessage(IMessageSinkMessage message) => true;
    }

    private sealed class EmptyFrameworkOptions : ITestFrameworkDiscoveryOptions, ITestFrameworkExecutionOptions
    {
        private readonly Dictionary<string, object?> values = new(StringComparer.Ordinal);

        public TValue? GetValue<TValue>(string name) =>
            values.TryGetValue(name, out var value) && value is TValue typed ? typed : default;

        public void SetValue<TValue>(string name, TValue value) => values[name] = value;

        public string ToJson() => "{}";
    }
}
