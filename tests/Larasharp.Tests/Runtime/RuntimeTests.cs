using System.Globalization;
using System.Net;
using Larasharp.Host;
using Larasharp.Host.Http;
using Larasharp.Platform.Core;
using Larasharp.Platform.Drivers;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Larasharp.Tests.Database;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Runtime;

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
        var line = CommandLine.Create(Root);
        RuntimeSetup.Register(line, Root);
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
        var configuration = (await File.ReadAllLinesAsync(PathName, token).ConfigureAwait(true)).Where(row => !row.StartsWith("DB_", StringComparison.Ordinal));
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
        var line = CommandLine.Create(Root);
        RuntimeSetup.Register(line, Root);
        async Task<string> Migrate()
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(0, await line.RunAsync(["migrate"], output, TextWriter.Null).ConfigureAwait(true));
            return output.ToString();
        }
        var batches = await Migrate().ConfigureAwait(true);
        Assert.Contains("history.sql", batches, StringComparison.Ordinal);
        Assert.Equal(batches, await Migrate().ConfigureAwait(true));
        var app = Api.Create(["--urls", "http://127.0.0.1:0"], Root);
        await using var lifetime = app.ConfigureAwait(true);
        await app.StartAsync(token).ConfigureAwait(true);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative), token).ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await app.StopAsync(token).ConfigureAwait(true);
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
        var setup = new ApiSetup
        {
            Routes = routes => routes.MapGet("/failure", IResult () => throw new InvalidOperationException("test")),
        };
        await using var app = Api.Create(["--environment", "Development", "--urls", "http://127.0.0.1:0"], setup, Root);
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
        await using var app = Api.Create([], Root);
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
        await app.StopAsync(token);
        var log = await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(Path.Combine(Root, "storage", "logs"))), token);
        Assert.Contains("http.completed", log, StringComparison.Ordinal);
        Assert.DoesNotContain("signature", log, StringComparison.Ordinal);
    }
}
