using Larasharp.Installer;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Installer;

public sealed class InstallerValidationTests
{
    [Theory]
    [InlineData("sqlite")]
    [InlineData("postgres")]
    [InlineData("none")]
    public void ApplicationInstallsOnlyItsDatabase(string database)
    {
        var project = ProjectTemplates.AppProject("Example", new InstallerOptions { Database = database });
        Assert.Equal(database == "sqlite", project.Contains("Larasharp.Database.Sqlite", StringComparison.Ordinal));
        Assert.Equal(database == "postgres", project.Contains("Larasharp.Database.Postgres", StringComparison.Ordinal));
        Assert.Contains("Larasharp.Authentication.Jwt", project, StringComparison.Ordinal);
        Assert.Contains("Larasharp.Hashing.Bcrypt", project, StringComparison.Ordinal);
    }

    [Fact]
    public void NormalizesValidProjectNamesToPascalCase()
    {
        (string Input, string Expected)[] cases =
        [
            ("my-shop", "MyShop"),
            ("acme_api", "AcmeApi"),
            ("my.cool-app", "MyCoolApp"),
            ("my app", "MyApp"),
            ("DemoApp", "DemoApp"),
            ("app2", "App2"),
            ("order-2-cash", "Order2Cash"),
        ];

        foreach (var (input, expected) in cases)
            Assert.Equal(expected, InstallerOptions.ToNamespace(input));
    }

    [Fact]
    public void RejectsInvalidOrReservedNamespaces()
    {
        AssertInvalidCases(value => InstallerOptions.ToNamespace(value), new Dictionary<string, string[]>
        {
            ["must not be empty"] = ["", "   "],
            ["not start with a digit"] = ["123app", "---123"],
            ["must contain an ASCII letter"] = ["___"],
            ["reserved namespace"] = ["system", "Microsoft", "larasharp", "console", "Application", "program", "providers", "packages", "xunit", "test-api", "starter-tests", "task", "file", "path", "guid"],
        });
    }

    [Fact]
    public void RejectsUnsafeTargetPaths()
    {
        AssertInvalidCases(InstallerValidator.ValidateTargetPath, new Dictionary<string, string[]>
        {
            ["must not be empty"] = ["", "   "],
            ["must not contain '..'"] = ["..", "../escape", "apps/../../escape", "apps\\..\\escape"],
            ["control characters"] = ["bad\0name", "bad\nname", "bad\u007fname"],
            ["invalid path characters"] = ["bad*name", "bad?name", "bad<name", "bad>name", "bad|name", "bad\"name", "apps/bad:name", "C:"],
            ["reserved name"] = ["CON", "nul.txt", "nested/prn", "com1", "LPT9."],
        });
    }

    private static void AssertInvalidCases(Action<string> action, Dictionary<string, string[]> groups)
    {
        foreach (var (expectedError, inputs) in groups)
        {
            foreach (var input in inputs)
            {
                var exception = Assert.Throws<InvalidDataException>(() => action(input));
                Assert.Contains(expectedError, exception.Message, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void ResolvesRelativeCrossPlatformAndAbsoluteTargetsAndRejectsRoots()
    {
        using var workspace = new TempWorkspace();
        var baseDir = workspace.PathOf("larasharp-resolve-base");

        var (nested, nestedNs) = ProjectScaffolder.ResolveTarget(baseDir, "apps\\my-shop/");
        Assert.Equal(Path.Combine(baseDir, "apps", "my-shop"), nested);
        Assert.Equal("MyShop", nestedNs);

        var (cwd, cwdNs) = ProjectScaffolder.ResolveTarget(baseDir, "./");
        Assert.Equal(baseDir, cwd);
        Assert.Equal("LarasharpResolveBase", cwdNs);

        var absoluteInput = Path.Combine(baseDir, "abs-demo");
        var (absDir, absNs) = ProjectScaffolder.ResolveTarget(baseDir, absoluteInput);
        Assert.Equal(absoluteInput, absDir);
        Assert.Equal("AbsDemo", absNs);

        if (OperatingSystem.IsWindows())
            InstallerValidator.ValidateTargetPath("C:\\work\\demo-app");
        else
            Assert.Throws<InvalidDataException>(() => InstallerValidator.ValidateTargetPath("C:\\work\\demo-app"));

        var rootPath = Path.GetPathRoot(baseDir)!;
        var rootError = Assert.Throws<InvalidDataException>(() => ProjectScaffolder.ResolveTarget(baseDir, rootPath));
        Assert.Contains("filesystem root", rootError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidatesGitBranchNames()
    {
        string[] valid = ["main", "develop", "feature/auth-v2", "release-1.0"];
        foreach (var branch in valid)
            Assert.Equal(branch, InstallerValidator.ValidateBranch(branch));

        string[] invalid =
        [
            "", "-q", "--template=/tmp/evil", ".hidden", "/main", "main/", "main.", "main.lock",
            "a..b", "a//b", "a@{b}", "a/.b", "a.lock/b", "@",
            "bad branch", "bad~branch", "bad^branch", "bad:branch", "bad?branch", "bad*branch",
            "bad[branch", "bad\\branch", "bad\nbranch", "bad\u007fbranch",
        ];
        foreach (var branch in invalid)
            Assert.Throws<InvalidDataException>(() => InstallerValidator.ValidateBranch(branch));
    }

    [Fact]
    public void ValidatesFrameworkVersionsAndNuGetSources()
    {
        string[] validVersions = ["0.1.0", "2.3.4", "1.2.3.4", "1.0.0-preview.1", "1.0.0-rc.1+build.42"];
        foreach (var version in validVersions)
            Assert.Equal(version, InstallerValidator.ValidateFrameworkVersion(version));

        string[] invalidVersions = ["", "1.0", "abc", "-1.0.0", "1.0.0\" /><evil", "1.0.0-", "1.0.0+"];
        foreach (var version in invalidVersions)
            Assert.Throws<InvalidDataException>(() => InstallerValidator.ValidateFrameworkVersion(version));

        string[] validSources =
        [
            "https://api.nuget.org/v3/index.json",
            "http://localhost:5000/v3/index.json",
            "file:///tmp/feed",
            "/tmp/feed",
            "./local-feed",
        ];
        foreach (var source in validSources)
            Assert.Equal(source, InstallerValidator.ValidateSource(source));

        string[] invalidSources = ["", "ftp://example.test/feed", "javascript://alert", "http://[invalid", "bad\nsource"];
        foreach (var source in invalidSources)
            Assert.Throws<InvalidDataException>(() => InstallerValidator.ValidateSource(source));
    }

    [Fact]
    public void ResolvesRelativeSourcesAgainstWorkingDirectoryAndPreservesRootedAndUris()
    {
        using var workspace = new TempWorkspace();
        var baseDir = workspace.PathOf("larasharp-source-base");
        Assert.Null(InstallerValidator.ResolveSource(null, baseDir));
        Assert.Null(InstallerValidator.ResolveSource("   ", baseDir));
        Assert.Equal(Path.GetFullPath("./feed", baseDir), InstallerValidator.ResolveSource("./feed", baseDir));
        Assert.Equal("https://api.nuget.org/v3/index.json", InstallerValidator.ResolveSource("https://api.nuget.org/v3/index.json", baseDir));
        var rooted = Path.Combine(baseDir, "abs-feed");
        Assert.Equal(rooted, InstallerValidator.ResolveSource(rooted, baseDir));
    }

    [Fact]
    public void TemplatesEscapeXmlAndUseNet11TestRunCommand()
    {
        var packages = ProjectTemplates.PackagesProps(new InstallerOptions { FrameworkVersion = "1.0.0-a&b" });
        Assert.Contains("Version=\"1.0.0-a&amp;b\"", packages, StringComparison.Ordinal);

        var nuget = ProjectTemplates.NuGetConfig("https://example.test/feed?a=1&b=2");
        Assert.Contains("https://example.test/feed?a=1&amp;b=2", nuget, StringComparison.Ordinal);

        var readme = ProjectTemplates.Readme("Cedar");
        Assert.Contains("dotnet run --project tests", readme, StringComparison.Ordinal);
        Assert.Contains("dotnet run --project tests -- --affected", readme, StringComparison.Ordinal);
        Assert.Contains("dotnet test -- --affected", readme, StringComparison.Ordinal);

        Assert.Contains(".larasharp/", ProjectTemplates.GitIgnore(), StringComparison.Ordinal);

        var testApi = ProjectTemplates.TestApiHelper("Cedar");
        Assert.Contains("ArgumentNullException.ThrowIfNull(client);", testApi, StringComparison.Ordinal);
    }

    [Fact]
    public void CustomizeEnvNormalizesCrlfAndEnablesRedisConnectionForRedisDrivers()
    {
        const string sample = "APP_NAME=Larasharp\r\nDB_HOST=localhost\r\nCACHE_STORE=array\r\nQUEUE_CONNECTION=sync\r\nMAIL_MAILER=log\r\n# REDIS_CONNECTION=localhost:6379\r\nFILESYSTEM_KEY=change-me\r\n";

        var redisCache = ProjectScaffolder.CustomizeEnv(sample, "Cedar", new InstallerOptions { Cache = "redis" }, generateKey: false);
        Assert.DoesNotContain("\r\n", redisCache, StringComparison.Ordinal);
        Assert.Contains("\nREDIS_CONNECTION=localhost:6379\n", redisCache, StringComparison.Ordinal);
        Assert.Contains("FILESYSTEM_KEY=change-me", redisCache, StringComparison.Ordinal);

        var redisQueue = ProjectScaffolder.CustomizeEnv(sample, "Cedar", new InstallerOptions { Queue = "redis" }, generateKey: true);
        Assert.Contains("\nREDIS_CONNECTION=localhost:6379\n", redisQueue, StringComparison.Ordinal);
        Assert.DoesNotContain("FILESYSTEM_KEY=change-me", redisQueue, StringComparison.Ordinal);

        var noRedis = ProjectScaffolder.CustomizeEnv(sample, "Cedar", new InstallerOptions(), generateKey: false);
        Assert.Contains("# Requires Larasharp.Redis\n# REDIS_CONNECTION=localhost:6379\n", noRedis, StringComparison.Ordinal);
    }
}
