using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.App.Bootstrap;
using Larasharp.Tests.Support.Http;
using Larasharp.App.Console.Commands;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Integration.Database;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Notifications;
using System.Globalization;
using System.Diagnostics;
using System.Net;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Feature.Bootstrap;

public sealed class RuntimeTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("runtime ");
    private string Root => directory.FullName;
    private string PathName => Path.Combine(Root, ".env");

    public RuntimeTests()
    {
        var source = ProjectRoot.Find(AppContext.BaseDirectory);
        File.Copy(Path.Combine(source, ".env.example"), Path.Combine(Root, ".env.example"));
    }

    public void Dispose() => directory.Delete(true);

    [Fact]
    public async Task CommandsProtectCredentialsAndNeverOverwriteConfiguration()
    {
        var line = CommandRegistry.Create(Root);
        RuntimeCommands.Register(line, Root);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Throws<FileNotFoundException>(() => EnvironmentFile.Load(Root));
        Assert.Equal(0, await line.RunAsync(["about"], output, error));
        Assert.Equal(0, await line.RunAsync(["env:init"], output, error));
        var key = ApplicationOptions.Load(PathName).FileKey.Reveal();
        Assert.Equal(1, await line.RunAsync(["env:init"], output, error));
        Assert.Equal(key, ApplicationOptions.Load(PathName).FileKey.Reveal());
        Assert.Equal(0, await line.RunAsync(["cache:clear"], output, error));
        Assert.Equal(0, await line.RunAsync(["make:migration", "sample"], output, error));
        Assert.Single(Directory.GetFiles(Path.Combine(Root, "database", "migrations"), "*_sample.sql"));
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

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Requires PostgreSQL")]
    public Task MigratedApplicationServesHealth() =>
        TemplateDatabase.RunAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
            StartDatabaseHostAsync, TestContext.Current.CancellationToken);

    private async Task StartDatabaseHostAsync(string connectionString)
    {
        var token = TestContext.Current.CancellationToken;
        var database = new NpgsqlConnectionStringBuilder(connectionString);
        EnvironmentFile.Initialize(Root);
        var configuration = (await File.ReadAllLinesAsync(PathName, token).ConfigureAwait(true))
            .Where(row => !row.StartsWith("DB_", StringComparison.Ordinal))
            .Select(row => row switch
            {
                "QUEUE_CONNECTION=sync" => "QUEUE_CONNECTION=database",
                "MAIL_MAILER=log" => "MAIL_MAILER=array",
                _ => row,
            });
        await File.WriteAllLinesAsync(PathName, configuration.Concat([
            $"DB_HOST={database.Host}", $"DB_PORT={database.Port}", $"DB_DATABASE={database.Database}",
            $"DB_USERNAME={database.Username}", $"DB_PASSWORD={database.Password}",
        ]), token).ConfigureAwait(true);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "database"), "*.sql", SearchOption.AllDirectories))
        {
            var target = Path.Combine(Root, Path.GetRelativePath(AppContext.BaseDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        var line = CommandRegistry.Create(Root);
        RuntimeCommands.Register(line, Root);
        async Task<string> Migrate()
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(0, await line.RunAsync(["migrate"], output, TextWriter.Null).ConfigureAwait(true));
            return output.ToString();
        }
        await VerifyEnvironmentGuardAsync(connectionString, token).ConfigureAwait(true);
        var batches = await Migrate().ConfigureAwait(true);
        Assert.Contains("history.sql", batches, StringComparison.Ordinal);
        Assert.Equal(batches, await Migrate().ConfigureAwait(true));
        var app = Application.Create(["--urls", "http://127.0.0.1:0"], new ApplicationBuilderOptions { Services = TestRoutes.Controllers(typeof(HealthController)) }, Root);
        await using var lifetime = app.ConfigureAwait(true);
        await app.StartAsync(token).ConfigureAwait(true);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative), token).ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await VerifyQueueAsync(app.Services, token).ConfigureAwait(true);
        Assert.Equal(0, await line.RunAsync(["queue:work", "--once"], TextWriter.Null, TextWriter.Null).ConfigureAwait(true));
        await app.StopAsync(token).ConfigureAwait(true);
    }

    private static async Task VerifyQueueAsync(IServiceProvider provider, CancellationToken token)
    {
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<JobRegistry>().Add(typeof(InvoiceReady));
        var queue = services.GetRequiredService<QueueManager>();
        var source = services.GetRequiredService<NpgsqlDataSource>();
        var notify = services.GetRequiredService<Notifier>();
        var recipient = new Recipient("example") { Email = "example@example.test" };
        var transport = Assert.IsType<ArrayTransport>(services.GetRequiredService<INotificationTransport>());
        async Task<bool> Send(bool rollback) => await SqlSession.RunAsync<bool>(source, "test", "request", async _ =>
        {
            await notify.SendAsync(recipient, new InvoiceReady { DueAt = DateTimeOffset.UnixEpoch }, token).ConfigureAwait(true);
            return rollback ? throw new InvalidOperationException("Rollback") : true;
        }, cancellationToken: token).ConfigureAwait(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(true)).ConfigureAwait(true);
        Assert.Equal(0, await queue.SizeAsync(null, null, token).ConfigureAwait(true));
        Assert.True(await Send(false).ConfigureAwait(true));
        Assert.Equal(1, await queue.SizeAsync(null, null, token).ConfigureAwait(true));
        Assert.Empty(transport.Sent);
        var worker = new Worker(queue, new WorkerOptions());
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(token).ConfigureAwait(true));
        Assert.Single(transport.SentTo<InvoiceReady>(recipient));
    }

    [Fact(DisplayName = "LS-012__commands")]
    public async Task JobsUseLocalConfiguration()
    {
        EnvironmentFile.Initialize(Root);
        var line = CommandRegistry.Create(Root);
        RuntimeCommands.Register(line, Root);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        foreach (var name in new[] { "event:list", "schedule:list", "schedule:run", "schedule:clear-cache", "schedule:interrupt", "queue:failed" })
            Assert.Equal(0, await line.RunAsync([name], output, TextWriter.Null));
        Assert.Equal(1, await line.RunAsync(["schedule:test"], output, TextWriter.Null));
        Assert.Contains("No scheduled jobs", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("No failed jobs", output.ToString(), StringComparison.Ordinal);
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
        await using var app = Application.Create(["--environment", "Development", "--urls", "http://127.0.0.1:0"], setup, Root);
        await app.StartAsync(token);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var failure = await client.GetAsync(new Uri("/v1/failure", UriKind.Relative), token);
        Assert.Equal(HttpStatusCode.InternalServerError, failure.StatusCode);
        Assert.DoesNotContain("exception", await failure.Content.ReadAsStringAsync(token), StringComparison.Ordinal);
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
            await using var app = Application.Create([], setup, Root);
            var registration = app.Services.GetService<Larasharp.Framework.OpenApi.OpenApiSettings>();
            Assert.Equal(enabled, registration is not null);
            var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints);
            Assert.DoesNotContain(routes, route => route.DisplayName?.Contains("OpenApi", StringComparison.Ordinal) == true);
        }
    }

    [Fact]
    public void ProductionRequiresDatabase()
    {
        EnvironmentFile.Initialize(Root);
        var content = File.ReadAllLines(PathName).Where(row => !row.StartsWith("DB_", StringComparison.Ordinal)).ToArray();
        File.WriteAllLines(PathName, content);
        Assert.False(EnvironmentFile.Load(Root).DatabaseConfigured);
        File.WriteAllText(PathName, File.ReadAllText(PathName).Replace("APP_ENV=local", "APP_ENV=production", StringComparison.Ordinal));
        Assert.Equal("DB_PASSWORD", Assert.Throws<InvalidDataException>(() => EnvironmentFile.Load(Root)).Message);
    }

    [Fact(DisplayName = "LS-009__downloads")]
    public async Task DownloadsRequireValidSignaturesAndNeverLogThem()
    {
        EnvironmentFile.Initialize(Root);
        await using var app = Application.Create([], new ApplicationBuilderOptions { Services = TestRoutes.Controllers(typeof(DownloadController)) }, Root);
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
        var result = await ExecuteAsync("about", "testing");
        Assert.Equal(0, result.Exit);
        Assert.Contains("(testing) [.env.testing]", result.Output, StringComparison.Ordinal);
        Assert.Contains("File: .env.testing", (await ExecuteAsync("config:show", "testing")).Output, StringComparison.Ordinal);
        Assert.Equal(1, (await ExecuteAsync("about", "../local")).Exit);
        Assert.Equal(1, (await ExecuteAsync("about", "production")).Exit);
        Assert.Equal(1, (await ExecuteAsync("migrate:fresh", "production")).Exit);
        Assert.Equal(1, (await ExecuteAsync("db:seed", "production")).Exit);
        File.Delete(PathName);
        Assert.Equal(1, (await ExecuteAsync("about", "production")).Exit);
        Assert.Equal(0, (await ExecuteAsync("about", "local")).Exit);
    }

    private async Task<(int Exit, string Output)> ExecuteAsync(string command, string target)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            ArgumentList = { typeof(EnvironmentFile).Assembly.Location, command },
            WorkingDirectory = Root,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment = { ["APP_ENV"] = target },
        };
        using var process = Process.Start(start)!;
        var token = TestContext.Current.CancellationToken;
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token).ConfigureAwait(true);
        return (process.ExitCode, await output.ConfigureAwait(true) + await error.ConfigureAwait(true));
    }

    private async Task VerifyEnvironmentGuardAsync(string connectionString, CancellationToken token)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using var lifetime = connection.ConfigureAwait(true);
        await connection.OpenAsync(token).ConfigureAwait(true);
        var command = new NpgsqlCommand("create table environment_sentinel(id integer)", connection);
        await using var commandLifetime = command.ConfigureAwait(true);
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(true);
        var seed = Path.Combine(Root, "database", "queries", "seed.sql");
        await File.WriteAllTextAsync(seed, "insert into environment_sentinel values (1)", token).ConfigureAwait(true);
        foreach (var name in new[] { "migrate:fresh", "db:wipe", "migrate:reset", "migrate:refresh", "db:seed" })
            Assert.Equal(1, (await ExecuteAsync(name, "production").ConfigureAwait(true)).Exit);
        command.CommandText = "select count(*) from environment_sentinel";
        Assert.Equal(0L, await command.ExecuteScalarAsync(token).ConfigureAwait(true));
        command.CommandText = "drop table environment_sentinel";
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(true);
    }

    [Fact]
    public async Task NestedBindingsRestoreTheCallerAfterAnException()
    {
        EnvironmentFile.Initialize(Root);
        await using var app = Application.Create([], Root);
        await using var first = app.Services.CreateAsyncScope();
        await using var second = app.Services.CreateAsyncScope();
        await Providers.BindAsync(first.ServiceProvider, async () =>
        {
            var outer = ServiceScope.Services;
            Assert.Same(first.ServiceProvider.GetRequiredService<ApplicationServices>(), outer);
            await Assert.ThrowsAsync<InvalidDataException>(() => Providers.BindAsync(second.ServiceProvider, () =>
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
}
