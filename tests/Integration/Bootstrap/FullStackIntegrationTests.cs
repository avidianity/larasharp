using System.Collections.Concurrent;
using System.Diagnostics;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Authentication.Http;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Http;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Bootstrap;

public sealed class FullStackIntegrationTests : IDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("fullstack-int ");
    private string Root => directory.FullName;
    private string EnvPath => Path.Combine(Root, ".env");

    public static bool Configured =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TEST_DATABASE_URL"))
        && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DRIVER_REDIS"));

    public FullStackIntegrationTests()
    {
        var source = ProjectRoot.Find(AppContext.BaseDirectory);
        File.Copy(Path.Combine(source, ".env.example"), Path.Combine(Root, ".env.example"));
    }

    public void Dispose() => directory.Delete(true);

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Requires PostgreSQL and Redis")]
    public Task TransactionalHttpRequestRollsBackOrCommitsStickyWritesEventsContextTraceAndWorkerPersistence() =>
        TemplateDatabase.RunAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!, RunFullStackAsync, Token);

    private async Task RunFullStackAsync(string databaseConnectionString)
    {
        var redisAddress = Environment.GetEnvironmentVariable("DRIVER_REDIS")!;
        await PrepareWorkspaceAsync(databaseConnectionString, redisAddress).ConfigureAwait(true);

        var activities = new ConcurrentBag<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Microsoft.AspNetCore" or "Larasharp.Queue",
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activities.Add,
        };
        ActivitySource.AddActivityListener(listener);

        var state = new JourneyState();
        var setup = new ApplicationBuilderOptions
        {
            Services = services =>
            {
                services.AddSingleton(state);
                services.AddSingleton<IEventSubscriber>(state);
                services.AddKeyedSingleton<IDatabaseDriver>("pgsql", new TaggedPostgresDatabaseDriver());
                services.AddSingleton(new JwtOptions { SigningKey = JwtSigningKey.FromSymmetric(JourneyState.JwtSecret) });
                new JwtAuthenticationServiceProvider().Register(services);
                services.AddTransient<FullStackController>();
                TestRoutes.Controllers(typeof(FullStackController))(services);
                var registry = services.Last(d => d.ServiceType == typeof(JobRegistry) && !d.IsKeyedService).ImplementationInstance as JobRegistry;
                registry?.Add(typeof(PersistOrderAuditJob));
            },
            Middleware = app => app.UseLarasharpAuthentication("jwt"),
        };

        var app = Application.Configure().CreateWeb(["--urls", "http://127.0.0.1:0", "--Logging:Console:LogLevel:Default=None"], setup, Root);
        await using var appLifetime = app.ConfigureAwait(true);
        var client = await app.StartTestClientAsync(Token).ConfigureAwait(true);

        string? cacheKeyToClean = null;
        try
        {
            await CreateTablesAsync(app.Services).ConfigureAwait(true);
            var token = await JourneyState.IssueJwtAsync(app, "alice", Token).ConfigureAwait(true);
            var authed = client.WithBearerToken(token.AccessToken);

            // 1. Rolled-back transaction discards DB row, queued job, and [AfterCommit] event listener.
            var rolledBack = await authed.PostJsonAsync("/v1/fullstack/orders?reference=ORD-ROLLBACK&rollback=true", null, Token).ConfigureAwait(true);
            rolledBack.AssertStatus(System.Net.HttpStatusCode.InternalServerError);

            using (var checkScope = app.Services.CreateScope())
            {
                var db = checkScope.ServiceProvider.GetRequiredService<IDatabaseConnection>();
                var queue = checkScope.ServiceProvider.GetRequiredService<QueueManager>();
                Assert.Equal(0L, await db.ScalarAsync<long>(SqlQuery.Raw("select count(*) from journey_orders"), Token).ConfigureAwait(true));
                Assert.Equal(0L, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
                Assert.Empty(state.CommittedEvents);
            }

            // 2. Committed transaction proves sticky write routing across nested async helper, commits row, fires [AfterCommit] event, and enqueues job.
            var reference = $"ORD-{Guid.NewGuid():N}";
            cacheKeyToClean = $"audit:{reference}";
            var committed = await authed.PostJsonAsync($"/v1/fullstack/orders?reference={reference}&rollback=false", null, Token).ConfigureAwait(true);
            committed
                .AssertOk()
                .AssertJsonPath("reference", reference)
                .AssertJsonPath("before_write", "larasharp-read")
                .AssertJsonPath("after_write", "larasharp-write");

            var httpTraceId = committed.JsonNode()!["trace_id"]!.GetValue<string>();
            Assert.False(string.IsNullOrWhiteSpace(httpTraceId));

            // Fresh request starts on read replica again (sticky state is strictly request-scoped).
            (await authed.GetJsonAsync("/v1/fullstack/pool", Token).ConfigureAwait(true))
                .AssertOk()
                .AssertJsonPath("pool", "larasharp-read");

            var committedEvent = Assert.Single(state.CommittedEvents);
            Assert.Equal(reference, committedEvent.Reference);
            Assert.Equal("alice", committedEvent.Actor);

            // 3. Real Worker pops job from PostgreSQL queue, hydrates visible + hidden Context, links parent W3C span, and writes to PostgreSQL + Redis cache.
            using (var workerScope = app.Services.CreateScope())
            {
                var queue = workerScope.ServiceProvider.GetRequiredService<QueueManager>();
                Assert.Equal(1L, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
                var worker = new Worker(queue, new WorkerOptions { Tries = 1 });
                Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token).ConfigureAwait(true));
                Assert.Equal(0L, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
            }

            var publishSpan = Assert.Single(activities, a => a.DisplayName.StartsWith("queue.publish", StringComparison.Ordinal) && a.TraceId.ToString() == httpTraceId);
            var processSpan = Assert.Single(activities, a => a.DisplayName.StartsWith("queue.process", StringComparison.Ordinal) && a.TraceId.ToString() == httpTraceId);
            Assert.Equal(ActivityKind.Producer, publishSpan.Kind);
            Assert.Equal(ActivityKind.Consumer, processSpan.Kind);
            Assert.Equal(publishSpan.SpanId, processSpan.ParentSpanId);

            using (var verifyScope = app.Services.CreateScope())
            {
                var db = verifyScope.ServiceProvider.GetRequiredService<IDatabaseConnection>();
                var cache = verifyScope.ServiceProvider.GetRequiredService<CacheStore>();

                var orderCount = await db.ScalarAsync<long>(
                    SqlQuery.From($"select count(*) from journey_orders where reference = {reference} and actor = {"alice"}"),
                    Token).ConfigureAwait(true);
                Assert.Equal(1L, orderCount);

                var audit = await db.QuerySingleAsync(
                    SqlQuery.From($"select tenant, hidden_token, trace_id, parent_span_id from journey_audits where reference = {reference}"),
                    reader => (Tenant: reader.GetString(0), Hidden: reader.GetString(1), TraceId: reader.GetString(2), ParentSpanId: reader.GetString(3)),
                    Token).ConfigureAwait(true);

                Assert.Equal("fullstack-acme", audit.Tenant);
                Assert.Equal("fullstack-hidden-99", audit.Hidden);
                Assert.Equal(httpTraceId, audit.TraceId);
                Assert.Equal(publishSpan.SpanId.ToString(), audit.ParentSpanId);

                var cached = await cache.GetAsync(cacheKeyToClean).ConfigureAwait(true);
                Assert.Equal($"fullstack-acme|fullstack-hidden-99|{httpTraceId}", cached);
            }
        }
        finally
        {
            if (cacheKeyToClean is not null)
            {
                using var cleanupScope = app.Services.CreateScope();
                await cleanupScope.ServiceProvider.GetRequiredService<CacheStore>().ForgetAsync(cacheKeyToClean).ConfigureAwait(true);
            }

            await app.StopAsync(Token).ConfigureAwait(true);
        }
    }

    private async Task PrepareWorkspaceAsync(string databaseConnectionString, string redisAddress)
    {
        var db = new NpgsqlConnectionStringBuilder(databaseConnectionString);
        EnvironmentFile.Initialize(Root);
        var filtered = (await File.ReadAllLinesAsync(EnvPath, Token).ConfigureAwait(false))
            .Where(row => !row.StartsWith("DB_", StringComparison.Ordinal))
            .Select(row => row switch
            {
                "QUEUE_CONNECTION=sync" => "QUEUE_CONNECTION=database",
                "CACHE_STORE=array" => "CACHE_STORE=redis",
                _ => row,
            });
        await File.WriteAllLinesAsync(EnvPath, filtered.Concat([
            $"DB_HOST={db.Host}",
            $"DB_READ_HOSTS={db.Host}",
            "DB_STICKY=true",
            $"DB_PORT={db.Port}",
            $"DB_DATABASE={db.Database}",
            $"DB_USERNAME={db.Username}",
            $"DB_PASSWORD={db.Password}",
            $"REDIS_CONNECTION={redisAddress}",
        ]), Token).ConfigureAwait(false);

        foreach (var file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "database"), "*.sql", SearchOption.AllDirectories))
        {
            var target = Path.Combine(Root, Path.GetRelativePath(AppContext.BaseDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        var line = CommandRegistry.Create(Root);
        RuntimeCommands.Register(line, Application.Configure(), Root);
        Assert.Equal(0, await line.RunAsync(["migrate"], TextWriter.Null, TextWriter.Null).ConfigureAwait(false));
    }

    private static async Task CreateTablesAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IDatabaseConnection>();
        await db.ExecuteAsync(
            SqlQuery.Raw("create table journey_orders (reference text primary key, actor text not null)"),
            Token).ConfigureAwait(false);
        await db.ExecuteAsync(
            SqlQuery.Raw("create table journey_audits (reference text primary key, tenant text not null, hidden_token text not null, trace_id text not null, parent_span_id text not null)"),
            Token).ConfigureAwait(false);
    }
}
