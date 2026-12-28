using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Filesystem;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Http;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Feature.Bootstrap;

public sealed class RuntimeTests : IDisposable
{
    private readonly DirectoryInfo directory = RuntimeProcess.CreateWorkspace("runtime ");
    private string Root => directory.FullName;
    private string PathName => Path.Combine(Root, ".env");

    [Theory]
    [InlineData("?sig=private-sentinel")]
    [InlineData("#private-sentinel")]
    public async Task OverridingOriginDoesNotExposeOriginalUrl(string suffix)
    {
        TestEnvFile.Write(Root, new Dictionary<string, string> { ["FILESYSTEM_URL"] = "https://example.org/files/" + suffix });
        Assert.Equal("***", new ConfigRepository(SettingsStore.Load(PathName)).Masked()["FILESYSTEM_URL"]);
        var line = ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly)
            .WithConfig(config => config.Change<StorageOptions>((storage, _) =>
                storage with { Origin = new Uri("https://example.org/public/") })).CreateConsole(Root);
        foreach (var args in new string[][] { ["config:show"], ["config:show", "filesystem"], ["config:show", "FILESYSTEM_URL"] })
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(0, await line.RunAsync(args, output, TextWriter.Null));
            Assert.DoesNotContain("private-sentinel", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("FILESYSTEM_URL=***", output.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task UnselectedStorageDoesNotRequireContainer()
    {
        EnvironmentFile.Initialize(Root);
        await File.AppendAllTextAsync(PathName, "\nAZURE_STORAGE_CONNECTION=private-blob\n", TestContext.Current.CancellationToken);
        var line = CommandRegistry.Create(Root);
        RuntimeCommands.Register(line, Application.Configure(), Root);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await line.RunAsync(["about"], output, TextWriter.Null));
        Assert.Equal(0, await line.RunAsync(["config:show", "filesystem.azure"], output, TextWriter.Null));
        Assert.Contains("AZURE_STORAGE_CONNECTION=***", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("FILESYSTEM_KEY", output.ToString(), StringComparison.Ordinal);
        output.GetStringBuilder().Clear();
        Assert.Equal(0, await line.RunAsync(["config:show", "filesystem"], output, TextWriter.Null));
        Assert.Contains("FILESYSTEM_KEY=***", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("AZURE_STORAGE_CONNECTION=***", output.ToString(), StringComparison.Ordinal);
        TestEnvFile.Write(Root, new Dictionary<string, string> { ["FILESYSTEM_DISK"] = "azure" });
        Assert.Equal(1, await line.RunAsync(["about"], TextWriter.Null, output));
        Assert.Contains("AZURE_STORAGE_CONTAINER is required.", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("private-blob", output.ToString(), StringComparison.Ordinal);
    }

    public void Dispose() => directory.Delete(true);

    [Fact]
    public async Task CommandsProtectCredentialsAndNeverOverwriteConfiguration()
    {
        var line = CommandRegistry.Create(Root);
        RuntimeCommands.Register(line, Application.Configure(), Root);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Throws<FileNotFoundException>(() => EnvironmentFile.Load(Root));
        Assert.Equal(0, await line.RunAsync(["about"], output, error));
        Assert.Equal(0, await line.RunAsync(["env:init"], output, error));
        var key = SettingsStore.Load(PathName).Get<StorageOptions>().FileKey.Reveal();
        Assert.Equal(1, await line.RunAsync(["env:init"], output, error));
        Assert.Equal(key, SettingsStore.Load(PathName).Get<StorageOptions>().FileKey.Reveal());
        Assert.Equal(0, await line.RunAsync(["cache:clear"], output, error));
        Assert.Equal(0, await line.RunAsync(["cache:prune"], output, error));
        Assert.Contains("0 expired cache entries deleted.", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await line.RunAsync(["make:migration", "sample"], output, error));
        Assert.Single(Directory.GetFiles(Path.Combine(Root, "database", "migrations", "pgsql"), "*_sample.sql"));
        Assert.Equal(1, await line.RunAsync(["migrate"], output, error));
        var content = (await File.ReadAllTextAsync(PathName, TestContext.Current.CancellationToken)).Replace("CACHE_STORE=array", "CACHE_STORE=redis", StringComparison.Ordinal)
            .Replace("FILESYSTEM_DISK=local", "FILESYSTEM_DISK=azure", StringComparison.Ordinal);
        await File.WriteAllTextAsync(PathName, content + "\nREDIS_CONNECTION=private-cache\nAZURE_STORAGE_CONNECTION=private-blob\nAZURE_STORAGE_CONTAINER=test", TestContext.Current.CancellationToken);
        Assert.Equal(0, await line.RunAsync(["config:show"], output, error));
        var text = output.ToString() + error;
        Assert.Contains("FILESYSTEM_KEY=***", text, StringComparison.Ordinal);
        Assert.DoesNotContain(key, text, StringComparison.Ordinal);
        Assert.DoesNotContain("private-", text, StringComparison.Ordinal);
        Assert.DoesNotContain("change-me", text, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "LS-012__commands")]
    public async Task JobsUseLocalConfiguration()
    {
        EnvironmentFile.Initialize(Root);
        var line = CommandRegistry.Create(Root);
        RuntimeCommands.Register(line, Application.Configure(), Root);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        foreach (var name in new[] { "event:list", "schedule:list", "schedule:run", "schedule:clear-cache", "schedule:interrupt", "queue:failed" })
            Assert.Equal(0, await line.RunAsync([name], output, TextWriter.Null));
        Assert.Equal(1, await line.RunAsync(["schedule:test"], output, TextWriter.Null));
        Assert.Contains("No scheduled jobs", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("No failed-job store is configured.", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await line.RunAsync(["queue:work", "--timeout=90", "--once"], output, TextWriter.Null));
        Assert.Equal(1, await line.RunAsync(["queue:prune-failed", "--hours=-1"], output, TextWriter.Null));
    }

    [Fact(DisplayName = "LS-011__http_configuration")]
    public async Task FileControlsErrorDetailsAndRequestLimit()
    {
        EnvironmentFile.Initialize(Root);
        var token = TestContext.Current.CancellationToken;
        var settings = (await File.ReadAllTextAsync(PathName, token))
            .Replace("APP_ENV=local", "APP_ENV=staging", StringComparison.Ordinal)
            .Replace("RATE_LIMIT_PER_MINUTE=60", "RATE_LIMIT_PER_MINUTE=1", StringComparison.Ordinal);
        await File.WriteAllTextAsync(PathName, settings, token);
        var setup = new ApplicationBuilderOptions
        {
            Services = TestRoutes.Controllers(typeof(FailureController)),
        };
        await using var app = Application.Configure().CreateWeb(["--environment", "Development", "--urls", "http://127.0.0.1:0"], setup, Root);
        await app.StartAsync(token);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var failure = await client.GetAsync(new Uri("/v1/failure", UriKind.Relative), token);
        Assert.Equal(HttpStatusCode.InternalServerError, failure.StatusCode);
        Assert.DoesNotContain("exception", await failure.Content.ReadAsStringAsync(token), StringComparison.Ordinal);
        var path = Assert.Single(Directory.GetFiles(Path.Combine(Root, "storage", "logs"), "*.log"));
        var reports = await File.ReadAllLinesAsync(path, token);
        var report = Assert.Single(reports, line => line.Contains("exception.reported", StringComparison.Ordinal));
        Assert.Contains("FailureController.Failure", report, StringComparison.Ordinal);
        Assert.Contains("/v1/failure", report, StringComparison.Ordinal);
        using var limited = await client.GetAsync(new Uri("/missing", UriKind.Relative), token);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.Contains("Larasharp-Version"));
        await app.StopAsync(token);
    }

    [Fact]
    public async Task RegisteringOpenApiServicesDoesNotPublishARoute()
    {
        EnvironmentFile.Initialize(Root);
        var document = new Larasharp.Framework.OpenApi.OpenApiSettings("internal", "preview");
        foreach (var enabled in new[] { false, true })
        {
            var setup = new ApplicationBuilderOptions { OpenApi = document with { RegisterInHttpHost = enabled } };
            await using var app = Application.Configure().CreateWeb([], setup, Root);
            var registration = app.Services.GetService<Larasharp.Framework.OpenApi.OpenApiSettings>();
            Assert.Equal(enabled, registration is not null);
            var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints);
            Assert.DoesNotContain(routes, route => route.DisplayName?.Contains("OpenApi", StringComparison.Ordinal) == true);
        }
    }

    [Fact]
    public async Task ProductionRequiresDatabase()
    {
        var token = TestContext.Current.CancellationToken;
        EnvironmentFile.Initialize(Root);
        var content = (await File.ReadAllLinesAsync(PathName, token)).Where(row => !row.StartsWith("DB_", StringComparison.Ordinal)).ToArray();
        await File.WriteAllLinesAsync(PathName, content, token);
        var localOptions = EnvironmentFile.Load(Root);
        Assert.False(localOptions.Get<Larasharp.Framework.Database.PostgresSettings>().IsConfigured);
        var text = await File.ReadAllTextAsync(PathName, token);
        await File.WriteAllTextAsync(PathName, text.Replace("APP_ENV=local", "APP_ENV=production", StringComparison.Ordinal), token);
        var prodOptions = EnvironmentFile.Load(Root);
        var services = new ServiceCollection();
        var config = new ConfigurationServiceProvider(prodOptions);
        config.Register(services);
        new Larasharp.Framework.Database.DatabaseServiceProvider().Register(services);
        new Larasharp.Framework.Database.PostgresDatabaseServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => config.BootAsync(provider, token));
        Assert.Equal("DB_PASSWORD is required.", error.Message);
    }

    [Fact(DisplayName = "LS-009__downloads")]
    public async Task DownloadsRequireValidSignaturesAndNeverLogThem()
    {
        EnvironmentFile.Initialize(Root);
        await using var app = Application.Configure().CreateWeb([], new ApplicationBuilderOptions { Services = TestRoutes.Controllers(typeof(DownloadController)) }, Root);
        app.Urls.Add("http://127.0.0.1:0");
        var token = TestContext.Current.CancellationToken;
        await app.StartAsync(token);
        using var scope = app.Services.CreateScope();
        var disk = scope.ServiceProvider.GetRequiredService<StorageDisk>();
        using var content = new MemoryStream([1, 2, 3]);
        await disk.PutAsync("private/item", content, cancellationToken: token);
        var url = disk.TemporaryUrl("private/item", TimeSpan.FromMinutes(1));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var denied = await client.GetAsync(new Uri(url.AbsolutePath, UriKind.Relative), token);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using var invalid = await client.GetAsync(new Uri(url.PathAndQuery + "0", UriKind.Relative), token);
        Assert.Equal(HttpStatusCode.NotFound, invalid.StatusCode);
        var bytes = await client.GetByteArrayAsync(new Uri(url.PathAndQuery, UriKind.Relative), token);
        Assert.Equal(content.ToArray(), bytes);

        var named = scope.ServiceProvider.GetRequiredService<FilesystemManager>().Disk("array");
        using var other = new MemoryStream([8, 9]);
        await named.PutAsync("private/item", other, Visibility.Public, token);
        Assert.NotEqual(disk.Url("private/item"), named.Url("private/item"));
        var target = new Uri(named.Url("private/item").PathAndQuery, UriKind.Relative);
        Assert.Equal(other.ToArray(), await client.GetByteArrayAsync(target, token));
        using var stillDenied = await client.GetAsync(new Uri(url.AbsolutePath, UriKind.Relative), token);
        Assert.Equal(HttpStatusCode.NotFound, stillDenied.StatusCode);
        await app.StopAsync(token);
        var log = await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(Path.Combine(Root, "storage", "logs"))), token);
        Assert.Contains("http.completed", log, StringComparison.Ordinal);
        Assert.DoesNotContain("signature", log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProcessEnvironmentSelectsOnePrivateFileAndRejectsConflicts()
    {
        EnvironmentFile.Initialize(Root);
        var selected = PathName + ".testing";
        File.Move(PathName, selected);
        var cancel = TestContext.Current.CancellationToken;
        var settings = await File.ReadAllTextAsync(selected, cancel);
        await File.WriteAllTextAsync(selected, settings.Replace("APP_ENV=local", "APP_ENV=testing", StringComparison.Ordinal), cancel);
        EnvironmentFile.Initialize(Root);
        var result = await RuntimeProcess.ExecuteAsync(Root, "about", "testing");
        Assert.Equal(0, result.Exit);
        Assert.Contains("(testing) [.env.testing]", result.Output, StringComparison.Ordinal);
        Assert.Contains("File: .env.testing", (await RuntimeProcess.ExecuteAsync(Root, "config:show", "testing")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await RuntimeProcess.ExecuteAsync(Root, "about", "../local")).Exit);
        Assert.Equal(1, (await RuntimeProcess.ExecuteAsync(Root, "about", "production")).Exit);
        Assert.Equal(1, (await RuntimeProcess.ExecuteAsync(Root, "migrate:fresh", "production")).Exit);
        Assert.Equal(1, (await RuntimeProcess.ExecuteAsync(Root, "db:seed", "production")).Exit);
        File.Delete(PathName);
        Assert.Equal(1, (await RuntimeProcess.ExecuteAsync(Root, "about", "production")).Exit);
        Assert.Equal(0, (await RuntimeProcess.ExecuteAsync(Root, "about", "local")).Exit);
    }

    [Fact]
    public async Task MissingConfigurationFileIsNamed()
    {
        (string, string) cache = ("MAINTENANCE_DRIVER", "cache");
        foreach (var command in new[] { "down", "up" })
            Assert.Equal(0, (await RuntimeProcess.ExecuteAsync(Root, command, "local")).Exit);
        Assert.Equal(0, (await RuntimeProcess.ExecuteAsync(Root, "about", "local", cache)).Exit);

        const string built = "The configuration file '.env' is missing. Create it, or set APP_NAME and the other settings in the process environment.";
        const string builtFile = "The configuration file '.env' is missing. Create it.";
        await AssertRefusedAsync(built, "down", "up");
        await AssertRefusedAsync(builtFile, "key:generate", "env:encrypt");
        await File.WriteAllTextAsync(Path.Combine(directory.CreateSubdirectory("app").FullName, "Shop.App.csproj"), "<Project />", TestContext.Current.CancellationToken);
        await AssertRefusedAsync(built.Replace("Create it,", "Create it with 'env:init',", StringComparison.Ordinal), "down", "up");
        await AssertRefusedAsync(builtFile.Replace("Create it.", "Create it with 'env:init'.", StringComparison.Ordinal), "key:generate", "env:encrypt");

        // Without the sample, env:init has nothing to copy.
        File.Delete(Path.Combine(Root, ".env.example"));
        await AssertRefusedAsync(built, "about", "down", "up");

        async Task AssertRefusedAsync(string message, params string[] commands)
        {
            foreach (var command in commands)
            {
                var (exit, _, error) = await RuntimeProcess.ExecuteStreamsAsync(Root, [command], "local", cache).ConfigureAwait(true);
                Assert.Equal((command, 1, message), (command, exit, error.Trim()));
            }
        }
    }

    [Theory]
    [InlineData("about")]
    [InlineData("up")]
    [InlineData("down")]
    public async Task EmptyFolderNamesTheMissingFile(string command)
    {
        File.Delete(Path.Combine(Root, ".env.example"));

        var (exit, _, error) = await RuntimeProcess.ExecuteStreamsAsync(Root, [command], "local");

        Assert.Equal(1, exit);
        Assert.Equal("The configuration file '.env' is missing. Create it, or set APP_NAME and the other settings in the process environment.", error.Trim());
    }

    [Fact]
    public void MissingFileKeepsItsNameInEveryReader()
    {
        var sample = Path.Combine(Root, ".env.example");
        File.Delete(sample);

        Assert.Equal(sample, Assert.Throws<FileNotFoundException>(() => SettingsStore.LoadLocalDefaults(Root)).FileName);
        Assert.Equal(PathName, Assert.Throws<FileNotFoundException>(() => SettingsStore.ReadFileRaw(PathName)).FileName);
        Assert.Equal(PathName, Assert.Throws<FileNotFoundException>(() => SettingsStore.Load(PathName)).FileName);
    }

    [Fact]
    public async Task MissingFileOfAnotherEnvironmentIsNamedWithoutACommandThatCannotCreateIt()
    {
        await File.WriteAllTextAsync(Path.Combine(directory.CreateSubdirectory("app").FullName, "Shop.App.csproj"), "<Project />", TestContext.Current.CancellationToken);

        var (exit, _, error) = await RuntimeProcess.ExecuteStreamsAsync(Root, ["env:encrypt", "--env=production"], "local");

        Assert.Equal(1, exit);
        Assert.Equal("The configuration file '.env.production' is missing. Create it.", error.Trim());
    }

    [Theory]
    [InlineData("database")]
    [InlineData("redis")]
    public async Task UnreachableStoreLeavesOnlyTheResultOnStandardOutput(string store)
    {
        EnvironmentFile.Initialize(Root);

        var (exit, output, error) = await RuntimeProcess.ExecuteStreamsAsync(
            Root, ["about", "--json"], "local",
            ("MAINTENANCE_DRIVER", "cache"), ("CACHE_STORE", store), ("REDIS_CONNECTION", "127.0.0.1:1,password=hunter2"),
            ("DB_HOST", "127.0.0.1"), ("DB_PORT", "1"), ("DB_DATABASE", "shop"), ("DB_USERNAME", "shop"), ("DB_PASSWORD", "hunter2"));

        Assert.Equal(0, exit);
        using var result = JsonDocument.Parse(output);
        Assert.Equal("unknown", result.RootElement.GetProperty("environment").GetProperty("maintenance").GetString());
        // Redis reports a closed port at once or only after its own time limit.
        Assert.Matches("^The maintenance state is unknown, because the maintenance driver 'cache' (could not be read|did not answer in time)\\.$", error.Trim());
    }

    [Fact]
    public async Task NestedBindingsRestoreTheCallerAfterAnException()
    {
        EnvironmentFile.Initialize(Root);
        await using var app = Application.Configure().CreateWeb([], root: Root);
        await using var first = app.Services.CreateAsyncScope();
        await using var second = app.Services.CreateAsyncScope();
        await FrameworkProviders.BindAsync(first.ServiceProvider, async () =>
        {
            var outer = ServiceScope.Services;
            Assert.Same(first.ServiceProvider.GetRequiredService<ApplicationServices>(), outer);
            await Assert.ThrowsAsync<InvalidDataException>(() => FrameworkProviders.BindAsync(second.ServiceProvider, () =>
            {
                var inner = ServiceScope.Services;
                Assert.Same(outer.Clock, inner.Clock);
                Assert.Same(outer.Config, inner.Config);
                Assert.Same(outer.Mail, inner.Mail);
                Assert.NotSame(outer.Queue, inner.Queue);
                Assert.NotSame(outer.Log, inner.Log);
                Assert.NotSame(outer.Event, inner.Event);
                Assert.NotSame(outer.Notify, inner.Notify);
                Assert.NotSame(outer.Storage, inner.Storage);
                Assert.NotSame(outer.Cache, inner.Cache);
                throw new InvalidDataException();
            })).ConfigureAwait(true);
            Assert.Same(outer, ServiceScope.Services);
        });
        Assert.Throws<InvalidOperationException>(() => ServiceScope.Services);
    }

    [Fact]
    public async Task CreateWebComposesExtraSetupMiddlewareWithApplicationMiddleware()
    {
        EnvironmentFile.Initialize(Root);
        var token = TestContext.Current.CancellationToken;
        var order = new List<string>();
        // Application.Configure() is shared by tests that run at the same time, so this test must not change it.
        var definition = ApplicationDefinition.Create(typeof(Application).Assembly).WithProviders(Providers.All).WithMiddleware(pipeline => pipeline.Use(async (_, next) =>
        {
            order.Add("app");
            await next().ConfigureAwait(false);
        }));
        var setup = new ApplicationBuilderOptions
        {
            Middleware = pipeline => pipeline.Use(async (_, next) =>
            {
                order.Add("setup");
                await next().ConfigureAwait(false);
            }),
        };
        await using var app = definition.CreateWeb(["--urls", "http://127.0.0.1:0"], setup, Root);
        await app.StartAsync(token);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync(new Uri("/missing", UriKind.Relative), token);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(["setup", "app"], order);
        await app.StopAsync(token);
    }
}
