using System.Diagnostics;
using Larasharp.Framework.Testing.Runner;
using Larasharp.Framework.Testing.Runner.Cli;
using Larasharp.Framework.Testing.Runner.Tia;
using Larasharp.Framework.Testing.Runner.Xunit;
using Xunit;

namespace Larasharp.Tests.Unit.Testing.Runner;

[Collection("RunnerSession")]
public sealed class TiaChangeDetectorTests
{
    [Fact]
    public void DetectsGitWorkingTreeUntrackedRenamesAndIgnoresRevertedEdits()
    {
        var repoDir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            RunGit(repoDir, "init");
            RunGit(repoDir, "config", "user.email", "test@example.com");
            RunGit(repoDir, "config", "user.name", "Test");

            Directory.CreateDirectory(Path.Combine(repoDir, "app"));
            var servicePath = Path.Combine(repoDir, "app", "Billing.cs");
            var renameSource = Path.Combine(repoDir, "app", "OldName.cs");
            var readmePath = Path.Combine(repoDir, "README.md");
            File.WriteAllText(servicePath, "class Billing { int V() => 1; }\n");
            File.WriteAllText(renameSource, "class OldName {}\n");
            File.WriteAllText(readmePath, "# Demo\n");
            RunGit(repoDir, "add", ".");
            RunGit(repoDir, "commit", "-m", "initial");
            var initialHead = RunGit(repoDir, "rev-parse", "HEAD").Trim();

            var store = new TiaStore(repoDir);
            var envFp = TiaEnvironmentFingerprint.Compute("Debug");
            RecordBaseline(store, repoDir, initialHead, envFp, "app/Billing.cs", "app/OldName.cs", "README.md");

            // Clean tree -> zero changes.
            var clean = TiaChangeDetector.Detect(repoDir, store.LoadSnapshot(), envFp);
            Assert.True(clean.UsedGit);
            Assert.False(clean.HasAnyChanges);
            Assert.False(clean.FullInvalidation);

            // Reverted edit (new mtime, same content) -> zero invalidations.
            File.WriteAllText(servicePath, "class Billing { int V() => 2; }\n");
            File.WriteAllText(servicePath, "class Billing { int V() => 1; }\n");
            File.SetLastWriteTimeUtc(servicePath, DateTime.UtcNow.AddSeconds(5));
            var reverted = TiaChangeDetector.Detect(repoDir, store.LoadSnapshot(), envFp);
            Assert.False(reverted.HasAnyChanges);

            // Modify tracked file + add untracked file + edit doc -> exact changes, no full invalidation.
            File.WriteAllText(servicePath, "class Billing { int V() => 3; }\n");
            File.WriteAllText(Path.Combine(repoDir, "app", "NewHelper.cs"), "class NewHelper {}\n");
            File.WriteAllText(readmePath, "# Updated docs\n");
            var edited = TiaChangeDetector.Detect(repoDir, store.LoadSnapshot(), envFp);
            Assert.Contains("app/Billing.cs", edited.ModifiedFiles);
            Assert.Contains("README.md", edited.ModifiedFiles);
            Assert.Contains("app/NewHelper.cs", edited.AddedFiles);
            Assert.False(edited.FullInvalidation);

            // Git rename committed and diffed against initialHead with --tia-base -> no rename hiding.
            RunGit(repoDir, "mv", "app/OldName.cs", "app/Renamed.cs");
            RunGit(repoDir, "add", ".");
            RunGit(repoDir, "commit", "-m", "rename");
            var commitDiff = TiaChangeDetector.Detect(repoDir, store.LoadSnapshot(), envFp);
            Assert.Contains("app/OldName.cs", commitDiff.DeletedFiles);
            Assert.Contains("app/Renamed.cs", commitDiff.AddedFiles);
            Assert.True(commitDiff.HasAnyChanges);
            Assert.NotEmpty(commitDiff.AllChangedPaths);

            var baseDiff = TiaChangeDetector.Detect(repoDir, store.LoadSnapshot(), envFp, explicitGitBase: initialHead);
            Assert.Contains("app/OldName.cs", baseDiff.DeletedFiles);
            Assert.Contains("app/Renamed.cs", baseDiff.AddedFiles);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(repoDir);
        }
    }

    [Fact]
    public void FallsBackToFilesystemWalkOutsideGitRepositories()
    {
        var dir = RunnerFixtureHarness.CreateTempDirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "app"));
            Directory.CreateDirectory(Path.Combine(dir, "bin"));
            var fileA = Path.Combine(dir, "app", "A.cs");
            var fileB = Path.Combine(dir, "app", "B.cs");
            File.WriteAllText(fileA, "class A {}\n");
            File.WriteAllText(fileB, "class B {}\n");
            File.WriteAllText(Path.Combine(dir, "bin", "Ignored.dll"), "ignored");

            var store = new TiaStore(dir);
            var envFp = TiaEnvironmentFingerprint.Compute("Debug");
            RecordBaseline(store, dir, null, envFp, "app/A.cs", "app/B.cs");

            var clean = TiaChangeDetector.Detect(dir, store.LoadSnapshot(), envFp);
            Assert.False(clean.UsedGit);
            Assert.False(clean.HasAnyChanges);

            File.WriteAllText(fileA, "class A { int X; }\n");
            File.Delete(fileB);
            File.WriteAllText(Path.Combine(dir, "app", "C.cs"), "class C {}\n");
            var changed = TiaChangeDetector.Detect(dir, store.LoadSnapshot(), envFp);
            Assert.False(changed.UsedGit);
            Assert.Equal(["app/A.cs"], changed.ModifiedFiles);
            Assert.Equal(["app/C.cs"], changed.AddedFiles);
            Assert.Equal(["app/B.cs"], changed.DeletedFiles);
        }
        finally
        {
            RunnerFixtureHarness.TryDeleteDirectory(dir);
        }
    }

    [Theory]
    [InlineData("app/App.csproj", true)]
    [InlineData("Directory.Packages.props", true)]
    [InlineData("packages.lock.json", true)]
    [InlineData("global.json", true)]
    [InlineData(".env", true)]
    [InlineData(".env.testing", true)]
    [InlineData("appsettings.Development.json", true)]
    [InlineData("config/DatabaseConfig.cs", true)]
    [InlineData("bootstrap/Application.cs", true)]
    [InlineData("app/Program.cs", true)]
    [InlineData("database/migrations/pgsql/001.sql", true)]
    [InlineData("database/seeders/DatabaseSeeder.cs", true)]
    [InlineData("framework/Database.Generators/Gen.cs", true)]
    [InlineData("tools/Generators/Custom.cs", true)]
    [InlineData("appsettings.txt", false)]
    [InlineData("app/Modules/Orders/OrderService.cs", false)]
    [InlineData("database/queries/pgsql/find_order.sql", false)]
    [InlineData("docs/testing.md", false)]
    [InlineData("README.md", false)]
    public void ClassifiesFullInvalidationTriggersAndDocsAccurately(string path, bool expectedFull)
    {
        var (full, reason) = TiaFullInvalidationClassifier.Classify([path], "fp1", "fp1");
        Assert.Equal(expectedFull, full);
        if (expectedFull)
            Assert.NotNull(reason);
        else
            Assert.Null(reason);
    }

    [Fact]
    public void EnvironmentFingerprintDriftTriggersFullInvalidationAndDocsIdentified()
    {
        var (coldFull, coldReason) = TiaFullInvalidationClassifier.Classify([], null, "fp2");
        Assert.False(coldFull);
        Assert.Null(coldReason);

        var (full, reason) = TiaFullInvalidationClassifier.Classify([], "fp1", "fp2");
        Assert.True(full);
        Assert.Contains("fingerprint", reason, StringComparison.OrdinalIgnoreCase);

        Assert.True(TiaFullInvalidationClassifier.IsDocumentationPath("docs/architecture.md"));
        Assert.True(TiaFullInvalidationClassifier.IsDocumentationPath("README.md"));
        Assert.True(TiaFullInvalidationClassifier.IsDocumentationPath("LICENSE"));
        Assert.True(TiaFullInvalidationClassifier.IsDocumentationPath("notes/guide.rst"));
        Assert.False(TiaFullInvalidationClassifier.IsDocumentationPath("app/Order.cs"));
        Assert.NotEmpty(Larasharp.Framework.Testing.Runner.Timings.ProjectIdentityResolver.ResolveConfiguration(typeof(TiaChangeDetectorTests).Assembly));
        Assert.NotEmpty(Larasharp.Framework.Testing.Runner.Timings.ProjectIdentityResolver.ResolveRepoRoot(typeof(string).Assembly));
    }

    [Fact]
    public async Task TiaResetOptionWipesLocalIndexAndAllowsZeroTestExitCode()
    {
        var framework = new ImpactTestFramework();
        await using var frameworkScope = framework.ConfigureAwait(false);
        var executor = (ImpactTestFrameworkExecutor)framework.GetExecutor(typeof(TiaChangeDetectorTests).Assembly);
        var summary = await RunnerFixtureHarness.RunWithOptionsAsync(
            executor,
            [],
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                [RunnerOptionNames.TiaReset] = [],
            });
        Assert.Contains(summary, static line => line.Contains("Larasharp TIA reset", StringComparison.Ordinal));
    }

    private static void RecordBaseline(
        TiaStore store,
        string root,
        string? gitHead,
        string envFp,
        params string[] relativePaths)
    {
        store.Commit(writer =>
        {
            if (gitHead is not null)
                writer.SetMetadata("git_head", gitHead);
            writer.SetMetadata("env_fingerprint", envFp);
            foreach (var rel in relativePaths)
            {
                var full = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
                var info = new FileInfo(full);
                writer.UpsertFile(rel, TiaChangeDetector.ComputeSha256(full), info.Length, info.LastWriteTimeUtc.Ticks);
            }
        });
    }

    private static string RunGit(string workingDirectory, params string[] args)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);

        using var process = System.Diagnostics.Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start git.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(15_000);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {stderr}");
        return stdout;
    }
}
