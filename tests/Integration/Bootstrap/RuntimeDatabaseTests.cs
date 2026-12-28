using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Integration.Database;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Http;
using Larasharp.Tests.Support.Notifications;
using Npgsql;
using System.Globalization;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Integration.Bootstrap;

public sealed class RuntimeDatabaseTests : IDisposable
{
    private readonly DirectoryInfo directory = RuntimeProcess.CreateWorkspace("runtime ");
    private string Root => directory.FullName;
    private string PathName => Path.Combine(Root, ".env");

    public void Dispose() => directory.Delete(true);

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
                "MAIL_MAILER=log" => "MAIL_MAILER=array\nNOTIFICATION_TRANSPORT=array",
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
        RuntimeCommands.Register(line, Application.Configure(), Root);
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
        await VerifyFailureReasonsAsync(line, token).ConfigureAwait(true);
        var app = Application.Configure().CreateWeb(["--urls", "http://127.0.0.1:0"], new ApplicationBuilderOptions { Services = TestRoutes.Controllers(typeof(HealthController)) }, Root);
        await using var lifetime = app.ConfigureAwait(true);
        await app.StartAsync(token).ConfigureAwait(true);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative), token).ConfigureAwait(true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await VerifyQueueAsync(app.Services, token).ConfigureAwait(true);
        Assert.Equal(0, await line.RunAsync(["queue:work", "--once"], TextWriter.Null, TextWriter.Null).ConfigureAwait(true));
        await app.StopAsync(token).ConfigureAwait(true);
    }

    private async Task VerifyFailureReasonsAsync(CommandRegistry line, CancellationToken token)
    {
        async Task<string> Fail(params string[] args)
        {
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(1, await line.RunAsync(args, TextWriter.Null, error).ConfigureAwait(true));
            return error.ToString();
        }
        var broken = Path.Combine(Root, "database", "migrations", "pgsql", "20270101000000_broken.sql");
        await File.WriteAllTextAsync(broken, "insert into missing_table values (1);", token).ConfigureAwait(true);
        Assert.Contains("Migration '20270101000000_broken.sql' failed: 42P01: relation \"missing_table\" does not exist", await Fail("migrate").ConfigureAwait(true), StringComparison.Ordinal);
        File.Delete(broken);
        Assert.Contains("Seeder 'Missing' is not registered.", await Fail("db:seed", "--class=Missing").ConfigureAwait(true), StringComparison.Ordinal);
        Assert.Contains("Step must be a positive integer.", await Fail("migrate:rollback", "--step=0").ConfigureAwait(true), StringComparison.Ordinal);
        Assert.Contains("Use letters, digits and underscores.", await Fail("make:migration", "bad/name").ConfigureAwait(true), StringComparison.Ordinal);

        var generic = RuntimeCommands.Message("failed");
        var originalEnv = await File.ReadAllTextAsync(PathName, token).ConfigureAwait(true);
        try
        {
            await ReplaceEnvLineAsync("DB_PASSWORD=", "DB_PASSWORD=wrong-password-sentinel", token).ConfigureAwait(true);
            var wrongPassword = await Fail("migrate:status").ConfigureAwait(true);
            Assert.DoesNotContain("wrong-password-sentinel", wrongPassword, StringComparison.Ordinal);
            Assert.Contains(generic, wrongPassword, StringComparison.Ordinal);
            Assert.DoesNotContain("28P01", wrongPassword, StringComparison.Ordinal);

            await File.WriteAllTextAsync(PathName, originalEnv, token).ConfigureAwait(true);
            await ReplaceEnvLineAsync("DB_DATABASE=", "DB_DATABASE=missing_db_sentinel", token).ConfigureAwait(true);
            var missingDatabase = await Fail("migrate:status").ConfigureAwait(true);
            Assert.Contains(generic, missingDatabase, StringComparison.Ordinal);
            Assert.DoesNotContain("3D000", missingDatabase, StringComparison.Ordinal);
            Assert.DoesNotContain("missing_db_sentinel", missingDatabase, StringComparison.Ordinal);
        }
        finally
        {
            await File.WriteAllTextAsync(PathName, originalEnv, token).ConfigureAwait(true);
        }
    }

    private async Task ReplaceEnvLineAsync(string prefix, string replacement, CancellationToken token)
    {
        var lines = await File.ReadAllLinesAsync(PathName, token).ConfigureAwait(true);
        await File.WriteAllLinesAsync(
            PathName,
            lines.Select(row => row.StartsWith(prefix, StringComparison.Ordinal) ? replacement : row),
            token).ConfigureAwait(true);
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
        async Task<bool> Send(bool rollback) => await SqlSession.RunAsync<bool>(source, new PostgresDatabaseDriver(), "test", "request", async _ =>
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

    private async Task VerifyEnvironmentGuardAsync(string connectionString, CancellationToken token)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using var lifetime = connection.ConfigureAwait(true);
        await connection.OpenAsync(token).ConfigureAwait(true);
        var command = new NpgsqlCommand("create table environment_sentinel(id integer)", connection);
        await using var commandLifetime = command.ConfigureAwait(true);
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(true);
        var seed = Path.Combine(Root, "database", "queries", "pgsql", "seed.sql");
        Directory.CreateDirectory(Path.GetDirectoryName(seed)!);
        await File.WriteAllTextAsync(seed, "insert into environment_sentinel values (1)", token).ConfigureAwait(true);
        foreach (var name in new[] { "migrate:fresh", "db:wipe", "migrate:reset", "migrate:refresh", "db:seed" })
            Assert.Equal(1, (await RuntimeProcess.ExecuteAsync(Root, name, "production").ConfigureAwait(true)).Exit);
        command.CommandText = "select count(*) from environment_sentinel";
        Assert.Equal(0L, await command.ExecuteScalarAsync(token).ConfigureAwait(true));
        command.CommandText = "drop table environment_sentinel";
        await command.ExecuteNonQueryAsync(token).ConfigureAwait(true);
    }
}
