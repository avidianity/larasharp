using Larasharp.Framework.Redis;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Cache;
using System.Security;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Cookies;
using Larasharp.Framework.Mail;
using Larasharp.Installer;
using Xunit;

namespace Larasharp.Tests.Unit.Installer;

public sealed class InstallerTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("larasharp-installer-");

    public void Dispose() => root.Delete(recursive: true);

    [Theory]
    [InlineData("")]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    [InlineData("new --help")]
    public async Task DisplaysHelpAndExitsZero(string input)
    {
        var args = string.IsNullOrEmpty(input) ? Array.Empty<string>() : input.Split(' ');
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, await InstallerApp.RunAsync(args, TextReader.Null, output, error, root.FullName, interactive: false));
        Assert.Contains("larasharp new <name>", output.ToString(), StringComparison.Ordinal);
        Assert.Empty(error.ToString());
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("-V")]
    public async Task DisplaysVersionAndExitsZero(string flag)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, await InstallerApp.RunAsync([flag], TextReader.Null, output, error, root.FullName, interactive: false));
        Assert.Contains("Larasharp Installer", output.ToString(), StringComparison.Ordinal);
        Assert.Empty(error.ToString());
    }

    [Fact]
    public async Task ScaffoldsCompleteProjectWithCustomDriversSourceAndGit()
    {
        var commands = new List<string>();
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await InstallerApp.RunAsync(
            [
                "new", "my-shop",
                "--db=none", "--cache", "redis", "--queue=redis", "--mail=smtp",
                "--git", "--branch=develop", "--framework-version=2.3.4", "--source=/tmp/feed", "-n",
            ],
            TextReader.Null,
            output,
            error,
            root.FullName,
            interactive: false,
            runner: (file, args, _, _, _) =>
            {
                commands.Add(file + " " + string.Join(' ', args));
                return Task.FromResult(0);
            });

        Assert.Equal(0, exit);
        Assert.Empty(error.ToString());
        Assert.Equal(
            ["dotnet restore", "git init -q -b develop", "git add -A", "git commit -q -m Initial Larasharp application"],
            commands);

        var appDir = Path.Combine(root.FullName, "my-shop");
        Assert.True(File.Exists(Path.Combine(appDir, "MyShop.slnx")));
        Assert.True(File.Exists(Path.Combine(appDir, "app", "MyShop.App.csproj")));
        Assert.True(File.Exists(Path.Combine(appDir, "tests", "MyShop.Tests.csproj")));
        Assert.False(Directory.Exists(Path.Combine(appDir, "database", "migrations")));
        Assert.True(File.Exists(Path.Combine(appDir, "database", "seeders", "DatabaseSeeder.cs")));
        Assert.False(File.Exists(Path.Combine(appDir, "database", "queries", "pgsql", "lock.sql")));
        Assert.True(File.Exists(Path.Combine(appDir, "config", "AppConfig.cs")));
        Assert.True(File.Exists(Path.Combine(appDir, "config", "AuthConfig.cs")));
        Assert.True(File.Exists(Path.Combine(appDir, "config", "CacheConfig.cs")));
        Assert.True(File.Exists(Path.Combine(appDir, "config", "CookiesConfig.cs")));
        Assert.True(File.Exists(Path.Combine(appDir, "config", "DatabaseConfig.cs")));
        Assert.True(File.Exists(Path.Combine(appDir, "config", "FilesystemsConfig.cs")));
        Assert.True(File.Exists(Path.Combine(appDir, "config", "HttpConfig.cs")));
        Assert.True(File.Exists(Path.Combine(appDir, "config", "LoggingConfig.cs")));
        Assert.True(File.Exists(Path.Combine(appDir, "config", "MailConfig.cs")));
        Assert.True(File.Exists(Path.Combine(appDir, "config", "OpenApiConfig.cs")));
        Assert.True(File.Exists(Path.Combine(appDir, "config", "QueueConfig.cs")));
        Assert.False(File.Exists(Path.Combine(appDir, "config", "ServicesConfig.cs")));
        Assert.True(File.Exists(Path.Combine(appDir, "bootstrap", "Providers.cs")));
        Assert.True(File.Exists(Path.Combine(appDir, "storage", "app", ".gitignore")));
        Assert.True(File.Exists(Path.Combine(appDir, "storage", "framework", ".gitignore")));
        Assert.True(File.Exists(Path.Combine(appDir, "storage", "logs", ".gitignore")));
        Assert.True(File.Exists(Path.Combine(appDir, "tests", "Unit", "ExampleUnitTests.cs")));
        Assert.Empty(Directory.GetFiles(Path.Combine(appDir, "app", "Console", "Commands"), "*.cs", SearchOption.AllDirectories));
        Assert.Contains("Larasharp.Bootstrap\" Version=\"2.3.4\"", await File.ReadAllTextAsync(Path.Combine(appDir, "Directory.Packages.props"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains("/tmp/feed", await File.ReadAllTextAsync(Path.Combine(appDir, "NuGet.Config"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains("NuGet.Config", await File.ReadAllTextAsync(Path.Combine(appDir, ".gitignore"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Contains("namespace MyShop.App.Bootstrap;", await File.ReadAllTextAsync(Path.Combine(appDir, "bootstrap", "Application.cs"), TestContext.Current.CancellationToken), StringComparison.Ordinal);

        var env = await File.ReadAllTextAsync(Path.Combine(appDir, ".env"), TestContext.Current.CancellationToken);
        var envExample = await File.ReadAllTextAsync(Path.Combine(appDir, ".env.example"), TestContext.Current.CancellationToken);
        Assert.Contains("# APP_KEY=", envExample, StringComparison.Ordinal);
        Assert.Contains("APP_KEY=base64:", env, StringComparison.Ordinal);
        Assert.Contains("APP_NAME=MyShop", env, StringComparison.Ordinal);
        Assert.Contains("CACHE_STORE=redis", env, StringComparison.Ordinal);
        Assert.Contains("QUEUE_CONNECTION=redis", env, StringComparison.Ordinal);
        Assert.Contains("MAIL_MAILER=smtp", env, StringComparison.Ordinal);
        Assert.Contains("MAIL_FROM_ADDRESS=hello@example.test", env, StringComparison.Ordinal);
        Assert.Contains("MAIL_HOST=localhost", env, StringComparison.Ordinal);
        Assert.Contains("MAIL_PORT=587", env, StringComparison.Ordinal);
        Assert.Contains("MAIL_STARTTLS=true", env, StringComparison.Ordinal);
        Assert.Contains("REDIS_CONNECTION=localhost:6379", env, StringComparison.Ordinal);
        Assert.DoesNotContain("\nDB_HOST=", env, StringComparison.Ordinal);
        Assert.DoesNotContain("FILESYSTEM_KEY=change-me", env, StringComparison.Ordinal);
        var loadedSmtp = SettingsStore.Load(Path.Combine(appDir, ".env"));
        Assert.NotNull(loadedSmtp.Get<EncryptionOptions>().Key);
        Assert.Equal(32, Encrypter.ParseKey(loadedSmtp.Get<EncryptionOptions>().Key!.Reveal()).Length);
        Assert.Equal("redis", loadedSmtp.Get<CacheOptions>().Store);
        Assert.Equal("redis", loadedSmtp.Get<QueueOptions>().Connection);
        Assert.Equal("localhost:6379", loadedSmtp.Get<RedisOptions>().Connection?.Reveal());
        Assert.Equal("localhost", loadedSmtp.Get<MailSettings>().Smtp.Host);
        Assert.Equal(587, loadedSmtp.Get<MailSettings>().Smtp.Port);

        using var sgOut = new StringWriter();
        using var sgErr = new StringWriter();
        Assert.Equal(0, await InstallerApp.RunAsync(
            ["new", "mail-sendgrid", "--mail=sendgrid", "--no-install", "-n"],
            TextReader.Null, sgOut, sgErr, root.FullName, interactive: false));
        Assert.True(File.Exists(Path.Combine(root.FullName, "mail-sendgrid", "database", "migrations", "pgsql", "20260101000000_history.sql")));
        Assert.True(File.Exists(Path.Combine(root.FullName, "mail-sendgrid", "database", "migrations", "pgsql", "20260101000001_jobs.sql")));
        var loadedSendGrid = SettingsStore.Load(Path.Combine(root.FullName, "mail-sendgrid", ".env"));
        Assert.Equal("sendgrid", loadedSendGrid.Get<MailSettings>().Mailer);
        Assert.NotNull(loadedSendGrid.Get<MailSettings>().SendGridApiKey);
        Assert.Equal("hello@example.test", loadedSendGrid.Get<MailSettings>().From);
        Assert.NotNull(loadedSendGrid.Get<EncryptionOptions>().Key);
        Assert.Equal(32, Encrypter.ParseKey(loadedSendGrid.Get<EncryptionOptions>().Key!.Reveal()).Length);
        Assert.Contains("cd my-shop", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("dotnet run --project tests", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet test", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task InteractiveModePromptsForMissingChoicesAndSupportsCurrentDirectory()
    {
        var work = Directory.CreateDirectory(Path.Combine(root.FullName, "acme-api"));
        using var input = new StringReader(".\n\n\n\n\nyes\n");
        using var output = new StringWriter();
        using var error = new StringWriter();
        var commands = new List<string>();

        var exit = await InstallerApp.RunAsync(
            ["new", "--no-install"],
            input,
            output,
            error,
            work.FullName,
            interactive: true,
            runner: (file, args, _, _, _) =>
            {
                commands.Add(file + " " + string.Join(' ', args));
                return Task.FromResult(0);
            });

        Assert.Equal(0, exit);
        Assert.True(File.Exists(Path.Combine(work.FullName, "AcmeApi.slnx")));
        Assert.DoesNotContain("cd .", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(3, commands.Count);
    }

    [Fact]
    public async Task InteractiveModeAcceptsExplicitChoicesAndRejectsBadAnswers()
    {
        using var input = new StringReader("billing\npostgres\ndatabase\ndatabase\narray\nno\n");
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await InstallerApp.RunAsync(["new", "--no-install"], input, output, error, root.FullName, interactive: true);
        Assert.Equal(0, exit);

        using var badYesNo = new StringReader("bad-app\n\n\n\n\nmaybe\n");
        using var errOut = new StringWriter();
        Assert.Equal(1, await InstallerApp.RunAsync(["new", "--no-install"], badYesNo, TextWriter.Null, errOut, root.FullName, interactive: true));
        Assert.Contains("Enter yes or no", errOut.ToString(), StringComparison.Ordinal);

        using var emptyName = new StringReader("\n");
        using var emptyErr = new StringWriter();
        Assert.Equal(1, await InstallerApp.RunAsync(["new", "--no-install"], emptyName, TextWriter.Null, emptyErr, root.FullName, interactive: true));
        Assert.Contains("must not be empty", emptyErr.ToString(), StringComparison.Ordinal);

        using var eofErr = new StringWriter();
        Assert.Equal(1, await InstallerApp.RunAsync(["new", "--no-install"], TextReader.Null, TextWriter.Null, eofErr, root.FullName, interactive: true));
        Assert.Contains("must not be empty", eofErr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectsNonEmptyDirectoryUnlessForceIsPassed()
    {
        var target = Directory.CreateDirectory(Path.Combine(root.FullName, "existing"));
        await File.WriteAllTextAsync(Path.Combine(target.FullName, "keep.txt"), "data", TestContext.Current.CancellationToken);

        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, await InstallerApp.RunAsync(["new", "existing", "--no-install", "-n"], TextReader.Null, output, error, root.FullName, interactive: false));
        Assert.Contains("--force", error.ToString(), StringComparison.Ordinal);
        Assert.Empty(output.ToString());

        using var forceError = new StringWriter();
        Assert.Equal(0, await InstallerApp.RunAsync(["new", "existing", "--no-install", "--force", "-n"], TextReader.Null, TextWriter.Null, forceError, root.FullName, interactive: false));
        Assert.True(File.Exists(Path.Combine(target.FullName, "Existing.slnx")));
    }

    [Fact]
    public async Task RejectsTargetWhenPathIsExistingFileEvenWithForce()
    {
        var blocker = Path.Combine(root.FullName, "blocked-app");
        await File.WriteAllTextAsync(blocker, "file", TestContext.Current.CancellationToken);

        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, await InstallerApp.RunAsync(["new", "blocked-app", "--force", "--no-install", "-n"], TextReader.Null, output, error, root.FullName, interactive: false));
        Assert.Contains("already exists as a file", error.ToString(), StringComparison.Ordinal);
        Assert.Empty(output.ToString());
    }

    [Fact]
    public async Task ResolvesRelativeSourceQuotesSpacedCdAndHandlesBrokenEnvSymlink()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await InstallerApp.RunAsync(
            ["new", "my shop", "--source", "./local-feed", "--no-install", "-n"],
            TextReader.Null,
            output,
            error,
            root.FullName,
            interactive: false);

        Assert.Equal(0, exit);
        Assert.Empty(error.ToString());
        Assert.Contains("cd \"my shop\"", output.ToString(), StringComparison.Ordinal);

        var appDir = Path.Combine(root.FullName, "my shop");
        var nugetConfig = await File.ReadAllTextAsync(Path.Combine(appDir, "NuGet.Config"), TestContext.Current.CancellationToken);
        Assert.Contains(Path.GetFullPath("./local-feed", root.FullName), nugetConfig, StringComparison.Ordinal);

        if (!OperatingSystem.IsWindows())
        {
            var envPath = Path.Combine(appDir, ".env");
            File.Delete(envPath);
            File.CreateSymbolicLink(envPath, Path.Combine(appDir, "missing-target"));

            Assert.Equal(0, await InstallerApp.RunAsync(
                ["new", "my shop", "--force", "--no-install", "-n"],
                TextReader.Null,
                TextWriter.Null,
                error,
                root.FullName,
                interactive: false));
            Assert.True(File.Exists(envPath));
            Assert.Null(new FileInfo(envPath).LinkTarget);
        }
    }

    [Fact]
    public async Task HandlesMissingProcessExecutableAndRunnerExceptionsCleanly()
    {
        using var missingOut = new StringWriter();
        using var missingErr = new StringWriter();
        Assert.Equal(1, await ProcessRunner.RunAsync("larasharp-missing-executable-xyz", [], root.FullName, missingOut, missingErr));
        Assert.Contains("Failed to start 'larasharp-missing-executable-xyz'", missingErr.ToString(), StringComparison.Ordinal);

        Exception[] exceptions =
        [
            new IOException("disk full"),
            new UnauthorizedAccessException("access denied"),
            new SecurityException("security blocked"),
        ];
        for (var i = 0; i < exceptions.Length; i++)
        {
            var thrown = exceptions[i];
            using var error = new StringWriter();
            Assert.Equal(1, await InstallerApp.RunAsync(
                ["new", $"err-app-{i}", "-n"],
                TextReader.Null,
                TextWriter.Null,
                error,
                root.FullName,
                interactive: false,
                runner: (_, _, _, _, _) => Task.FromException<int>(thrown)));
            Assert.Contains(thrown.Message, error.ToString(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(new[] { "unknown" }, "Unknown command")]
    [InlineData(new[] { "new" }, "Missing project name")]
    [InlineData(new[] { "new", "one", "two" }, "Unexpected argument")]
    [InlineData(new[] { "new", "app", "--unknown" }, "Unknown option")]
    [InlineData(new[] { "new", "app", "--database" }, "requires a value")]
    [InlineData(new[] { "new", "app", "--database=mysql" }, "Invalid value")]
    [InlineData(new[] { "new", "app", "--branch=" }, "must not be empty")]
    [InlineData(new[] { "new", "123app", "--no-install" }, "not start with a digit")]
    [InlineData(new[] { "new", "___", "--no-install" }, "must contain an ASCII letter")]
    public async Task RejectsInvalidArgumentsAndNames(string[] args, string expectedError)
    {
        using var error = new StringWriter();
        Assert.Equal(1, await InstallerApp.RunAsync(args, TextReader.Null, TextWriter.Null, error, root.FullName, interactive: false));
        Assert.Contains(expectedError, error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PropagatesRestoreAndGitFailuresAndRunsRealProcess()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, await InstallerApp.RunAsync(["new", "fail-restore", "-n"], TextReader.Null, output, error, root.FullName, interactive: false,
            runner: (_, _, _, _, _) => Task.FromResult(1)));

        for (var failAt = 1; failAt <= 3; failAt++)
        {
            var step = 0;
            var target = $"fail-git-{failAt}";
            Assert.Equal(1, await InstallerApp.RunAsync(["new", target, "--no-install", "--git", "-n"], TextReader.Null, output, error, root.FullName, interactive: false,
                runner: (_, _, _, _, _) => Task.FromResult(++step == failAt ? 1 : 0)));
        }

        using var procOut = new StringWriter();
        using var procErr = new StringWriter();
        Assert.Equal(0, await ProcessRunner.RunAsync("dotnet", ["--version"], root.FullName, procOut, procErr));
        Assert.False(string.IsNullOrWhiteSpace(procOut.ToString()));

        using var badOut = new StringWriter();
        using var badErr = new StringWriter();
        Assert.NotEqual(0, await ProcessRunner.RunAsync("git", ["rev-parse", "--verify", "nonexistent-ref"], root.FullName, badOut, badErr));
        Assert.False(string.IsNullOrWhiteSpace(badErr.ToString()));
    }

    [Fact]
    public async Task ScaffoldedConsumerAppUsesSnakeCaseDbNameRelaxedAppAnalyzersAndRootBoundTestApi()
    {
        var target = Path.Combine(root.FullName, "AcmeShop");
        var options = new InstallerOptions { NoInstall = true };
        await ProjectScaffolder.ScaffoldAsync(target, "AcmeShop", options);

        var ct = TestContext.Current.CancellationToken;
        var env = await File.ReadAllTextAsync(Path.Combine(target, ".env"), ct);
        Assert.Contains("DB_DATABASE=acme_shop", env, StringComparison.Ordinal);
        Assert.Contains("DB_USERNAME=acme_shop", env, StringComparison.Ordinal);

        var buildProps = await File.ReadAllTextAsync(Path.Combine(target, "Directory.Build.props"), ct);
        Assert.Contains("CA2007;CA1308", buildProps, StringComparison.Ordinal);

        var testApi = await File.ReadAllTextAsync(Path.Combine(target, "tests/Support/Http/TestApi.cs"), ct);
        Assert.Contains("ProjectRoot.Find(AppContext.BaseDirectory)", testApi, StringComparison.Ordinal);

        var consoleRoutes = await File.ReadAllTextAsync(Path.Combine(target, "routes/ConsoleRoutes.cs"), ct);
        Assert.Contains("using Larasharp.Framework.Scheduling;", consoleRoutes, StringComparison.Ordinal);
        Assert.Contains("schedule.Command<TCommand>()", consoleRoutes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InteractiveModeSkipsAlreadySpecifiedOptionsAndSupportsShortYesNoAnswers()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, await InstallerApp.RunAsync(
            [
                "new", "preset-app",
                "--database=postgres", "--cache=array", "--queue=sync", "--mail=log",
                "--git", "--no-install", "-f", "--no-interaction",
            ],
            TextReader.Null,
            output,
            error,
            root.FullName,
            interactive: true,
            runner: (_, _, _, _, _) => Task.FromResult(0)));

        // Re-scaffolding over an existing project with -f replaces .env cleanly.
        Assert.Equal(0, await InstallerApp.RunAsync(
            [
                "new", "preset-app",
                "--database=postgres", "--cache=array", "--queue=sync", "--mail=log",
                "--git", "--no-install", "-f",
            ],
            TextReader.Null,
            output,
            error,
            root.FullName,
            interactive: true,
            runner: (_, _, _, _, _) => Task.FromResult(0)));

        using var shortYes = new StringReader("short-yes\n\n\n\n\ny\n");
        Assert.Equal(0, await InstallerApp.RunAsync(["new", "--no-install"], shortYes, output, error, root.FullName, interactive: true,
            runner: (_, _, _, _, _) => Task.FromResult(0)));

        using var shortNo = new StringReader("short-no\n\n\n\n\nn\n");
        Assert.Equal(0, await InstallerApp.RunAsync(["new", "--no-install"], shortNo, output, error, root.FullName, interactive: true));

        using var defaultNo = new StringReader("default-no\n\n\n\n\n\n");
        Assert.Equal(0, await InstallerApp.RunAsync(["new", "--no-install"], defaultNo, output, error, root.FullName, interactive: true));

        using var eofInput = new StringReader("eof-app\n");
        Assert.Equal(0, await InstallerApp.RunAsync(["new", "--no-install"], eofInput, output, error, root.FullName, interactive: true));

        Assert.Equal(0, await InstallerApp.RunAsync(["new", "-h"], TextReader.Null, output, error, root.FullName, interactive: false));
        Assert.Equal(1, await InstallerApp.RunAsync(["new", "bad-switch", "--force=true"], TextReader.Null, output, error, root.FullName, interactive: false));
    }

    [Fact]
    public async Task ScaffoldedAppAppliesChangedCookieRateLimitAndHashingValues()
    {
        var token = TestContext.Current.CancellationToken;
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.Equal(0, await InstallerApp.RunAsync(
            ["new", "settings-app", "--database=none", "--cache=array", "--queue=sync", "--mail=log", "--no-install", "-n"],
            TextReader.Null,
            output,
            error,
            root.FullName,
            interactive: false));

        var appDir = Path.Combine(root.FullName, "settings-app");
        var appBootstrap = await File.ReadAllTextAsync(Path.Combine(appDir, "bootstrap", "Application.cs"), token);
        Assert.Contains("CookiesConfig.Configure(config);", appBootstrap, StringComparison.Ordinal);
        Assert.Contains("HttpConfig.Configure(config);", appBootstrap, StringComparison.Ordinal);
        Assert.DoesNotContain("AppConfig.ConfigureHttp", appBootstrap, StringComparison.Ordinal);

        var envPath = Path.Combine(appDir, ".env");
        var env = (await File.ReadAllTextAsync(envPath, token))
            .Replace("RATE_LIMIT_PER_MINUTE=60", "RATE_LIMIT_PER_MINUTE=180", StringComparison.Ordinal)
            + "\nCOOKIE_PATH=/app\nCOOKIE_SAME_SITE=strict\nHASH_DRIVER=argon2id\nARGON_MEMORY=32768\nBCRYPT_ROUNDS=10\n";
        await File.WriteAllTextAsync(envPath, env, token);

        var loaded = SettingsStore.Load(envPath);
        Assert.Equal("/app", loaded.Get<CookieDefaultsOptions>().Path);
        Assert.Equal("strict", loaded.Get<CookieDefaultsOptions>().SameSite);
        Assert.Equal(180, loaded.Get<RateLimitOptions>().PerMinute);
        Assert.Equal("argon2id", loaded.Get<HashingOptions>().Driver);
        Assert.Equal(32768, loaded.Get<ArgonOptions>().Memory);
        Assert.Equal(10, loaded.Get<BcryptOptions>().Rounds);
    }

    [Fact]
    public async Task ForceScaffoldRefusesDirectorySymlinksAndReplacesLeafSymlinksWithoutWritingTarget()
    {
        if (OperatingSystem.IsWindows())
            return;

        var token = TestContext.Current.CancellationToken;
        var outside = Directory.CreateDirectory(Path.Combine(root.FullName, "outside"));
        var outsideFile = Path.Combine(outside.FullName, "secret.txt");
        await File.WriteAllTextAsync(outsideFile, "untouched", token);

        var dirLinkApp = Directory.CreateDirectory(Path.Combine(root.FullName, "dir-link-app"));
        Directory.CreateSymbolicLink(Path.Combine(dirLinkApp.FullName, "config"), outside.FullName);

        using var dirErr = new StringWriter();
        Assert.Equal(1, await InstallerApp.RunAsync(
            ["new", "dir-link-app", "--force", "--no-install", "-n"],
            TextReader.Null, TextWriter.Null, dirErr, root.FullName, interactive: false));
        Assert.Contains("symbolic link", dirErr.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(outside.FullName, "AppConfig.cs")));

        var leafLinkApp = Directory.CreateDirectory(Path.Combine(root.FullName, "leaf-link-app"));
        var leafLink = Path.Combine(leafLinkApp.FullName, ".gitignore");
        File.CreateSymbolicLink(leafLink, outsideFile);

        using var leafErr = new StringWriter();
        Assert.Equal(0, await InstallerApp.RunAsync(
            ["new", "leaf-link-app", "--force", "--no-install", "-n"],
            TextReader.Null, TextWriter.Null, leafErr, root.FullName, interactive: false));
        Assert.Empty(leafErr.ToString());
        Assert.Equal("untouched", await File.ReadAllTextAsync(outsideFile, token));
        Assert.Null(new FileInfo(leafLink).LinkTarget);
    }

    [Fact]
    public async Task PartialScaffoldFailureCleansUpNewDirectoryAndPostScaffoldFailuresPrintRecoverySteps()
    {
        var newTarget = Path.Combine(root.FullName, "broken-new-app");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ProjectScaffolder.ScaffoldAsync(newTarget, "BrokenNewApp", new InstallerOptions { Database = "invalid-driver", NoInstall = true }));
        Assert.False(Directory.Exists(newTarget));

        var existingTarget = Directory.CreateDirectory(Path.Combine(root.FullName, "broken-existing-app")).FullName;
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ProjectScaffolder.ScaffoldAsync(existingTarget, "BrokenExistingApp", new InstallerOptions { Database = "invalid-driver", Force = true, NoInstall = true }));
        Assert.True(Directory.Exists(existingTarget));

        using var restoreErr = new StringWriter();
        Assert.Equal(1, await InstallerApp.RunAsync(
            ["new", "recovery-restore", "-n"],
            TextReader.Null, TextWriter.Null, restoreErr, root.FullName, interactive: false,
            runner: (_, _, _, _, _) => Task.FromResult(1)));
        Assert.Contains("dotnet restore", restoreErr.ToString(), StringComparison.Ordinal);

        using var gitErr = new StringWriter();
        Assert.Equal(1, await InstallerApp.RunAsync(
            ["new", "recovery-git", "--no-install", "--git", "-n"],
            TextReader.Null, TextWriter.Null, gitErr, root.FullName, interactive: false,
            runner: (_, _, _, _, _) => Task.FromResult(1)));
        Assert.Contains(".git", gitErr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GitIgnoreExcludesNuGetConfigOnlyForLocalSourceWithGit()
    {
        var token = TestContext.Current.CancellationToken;
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.Equal(0, await InstallerApp.RunAsync(
            ["new", "remote-git", "--source=https://example.test/v3/index.json", "--git", "--no-install", "-n"],
            TextReader.Null, output, error, root.FullName, interactive: false,
            runner: (_, _, _, _, _) => Task.FromResult(0)));
        Assert.DoesNotContain("NuGet.Config", await File.ReadAllTextAsync(Path.Combine(root.FullName, "remote-git", ".gitignore"), token), StringComparison.Ordinal);

        Assert.Equal(0, await InstallerApp.RunAsync(
            ["new", "local-no-git", "--source=/tmp/feed", "--no-install", "-n"],
            TextReader.Null, output, error, root.FullName, interactive: false));
        Assert.DoesNotContain("NuGet.Config", await File.ReadAllTextAsync(Path.Combine(root.FullName, "local-no-git", ".gitignore"), token), StringComparison.Ordinal);
    }
}
