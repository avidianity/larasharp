using Larasharp.Tests.Support.Database;
using System.Security.Cryptography;
using System.Text;
using Larasharp.App.Bootstrap;
using Larasharp.App.Providers;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Bootstrap.Http;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Process.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Hosting;
using Npgsql;
using StackExchange.Redis;
using Larasharp.Tests.Unit.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Bootstrap;

public sealed class BootstrapWiringUnitTests
{
    private static readonly string[] ExpectedBootstrapSql =
    [
        "http_schema",
        "http_claim",
        "http_claim_get",
        "http_claim_complete",
        "http_claim_abandon",
        "http_claim_release",
        "http_throttle",
        "http_throttle_release",
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ApplicationServicesDelegatesAllPropertiesLazilyToBackingScopeProvider()
    {
        using var emptyProvider = new ServiceCollection().BuildServiceProvider();
        var emptyApp = new ApplicationServices(emptyProvider);
        Assert.Throws<InvalidOperationException>(() => emptyApp.Clock);
        Assert.Throws<InvalidOperationException>(() => emptyApp.Cache);

        using var fixture = new Fixture();
        var dbPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        await File.AppendAllTextAsync(fixture.PathName, $"\nDB_PASSWORD={dbPassword}\n", Token);
        var options = ApplicationOptions.Load(fixture.PathName);

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = fixture.Root });
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        }));
        FrameworkProviders.Register(builder.Services, options, Application.Configure(), []);
        using var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var app = sp.GetRequiredService<ApplicationServices>();

        Assert.Same(sp.GetRequiredService<Clock>(), app.Clock);
        Assert.Same(sp.GetRequiredService<IContextRepository>(), app.Context);
        Assert.Same(sp.GetRequiredService<Log>(), app.Log);
        Assert.Same(sp.GetRequiredService<CacheStore>(), app.Cache);
        Assert.Same(sp.GetRequiredService<IDatabaseManager>(), app.Database);
        Assert.Same(sp.GetRequiredService<QueueManager>(), app.Queue);
        Assert.Same(sp.GetRequiredService<StorageDisk>(), app.Storage);
        Assert.Same(sp.GetRequiredService<IMailTransport>(), app.Mail);
        Assert.Same(sp.GetRequiredService<Notifier>(), app.Notify);
        Assert.Same(sp.GetRequiredService<IEventDispatcher>(), app.Event);
        Assert.Same(sp.GetRequiredService<IBroadcaster>(), app.Broadcast);
        Assert.Same(sp.GetRequiredService<IEncrypter>(), app.Crypt);
        Assert.Same(sp.GetRequiredService<IHashManager>(), app.Hash);
        Assert.Same(sp.GetRequiredService<IAuthManager>(), app.Auth);
        Assert.Same(sp.GetRequiredService<IProcessFactory>(), app.Process);
        Assert.Same(sp.GetRequiredService<ApplicationOptions>(), app.Config);
    }

    [Fact]
    public async Task ServiceScopeSupportsNestingRestoresOuterAfterFailureAndValidatesArguments()
    {
        using var providerA = new ServiceCollection().AddSingleton(new Clock()).BuildServiceProvider();
        using var providerB = new ServiceCollection().AddSingleton(new Clock()).BuildServiceProvider();
        var appA = new ApplicationServices(providerA);
        var appB = new ApplicationServices(providerB);

        await Assert.ThrowsAsync<ArgumentNullException>(() => ServiceScope.RunAsync(null!, () => Task.CompletedTask));
        await Assert.ThrowsAsync<ArgumentNullException>(() => ServiceScope.RunAsync(appA, null!));
        Assert.Throws<InvalidOperationException>(() => ServiceScope.Services);

        await ServiceScope.RunAsync(appA, async () =>
        {
            Assert.Same(appA, ServiceScope.Services);

            await ServiceScope.RunAsync(appB, () =>
            {
                Assert.Same(appB, ServiceScope.Services);
                return Task.CompletedTask;
            }).ConfigureAwait(false);

            Assert.Same(appA, ServiceScope.Services);

            await Assert.ThrowsAsync<InvalidOperationException>(() => ServiceScope.RunAsync(appB, () =>
            {
                Assert.Same(appB, ServiceScope.Services);
                throw new InvalidOperationException("inner boom");
            })).ConfigureAwait(false);

            Assert.Same(appA, ServiceScope.Services);
        });

        Assert.Throws<InvalidOperationException>(() => ServiceScope.Services);
    }

    [Fact]
    public void JobDiscoveryRegistersBuiltInsConcreteCandidatesInheritedQueuedEventsAndSkipsAbstractOrGeneric()
    {
        Assert.Throws<ArgumentNullException>(() => JobDiscovery.Discover(null!));

        var builtIns = JobDiscovery.Discover();
        var builtInTypes = builtIns.Types.ToHashSet();
        Assert.Contains(typeof(QueuedListenerJob), builtInTypes);
        Assert.Contains(typeof(SendEmailJob), builtInTypes);
        Assert.Contains(typeof(SendNotificationJob), builtInTypes);
        Assert.Contains(typeof(BroadcastEventJob), builtInTypes);

        var discovered = JobDiscovery.Discover(typeof(BootstrapWiringUnitTests).Assembly, typeof(AppServiceProvider).Assembly);
        var discoveredTypes = discovered.Types.ToHashSet();

        Assert.Contains(typeof(ConcreteSampleJob), discoveredTypes);
        Assert.Contains(typeof(ConcreteSampleNotification), discoveredTypes);
        Assert.Contains(typeof(ConcreteSampleBroadcast), discoveredTypes);
        Assert.DoesNotContain(typeof(AbstractSampleJob), discoveredTypes);
        Assert.DoesNotContain(typeof(GenericSampleJob<>), discoveredTypes);
        Assert.DoesNotContain(typeof(UnrelatedDto), discoveredTypes);

        Assert.NotNull(new ConcreteSampleJob());
        Assert.Single(new ConcreteSampleNotification().Via(new Recipient("user@example.test")));
        Assert.Single(new ConcreteSampleBroadcast().BroadcastOn());
        Assert.Equal(42, new GenericSampleJob<int> { Value = 42 }.Value);
        Assert.Equal("ok", new UnrelatedDto { Name = "ok" }.Name);
    }

    [Fact]
    public void EnvironmentFileGeneratesKeysRefusesOverwriteAndLoadsWorkspaceConfig()
    {
        using var workspace = new TempWorkspace("bootstrap-env-");
        var repoRoot = FindRepoRoot();
        var template = File.ReadAllText(Path.Combine(repoRoot, ".env.example"));
        workspace.WriteFile(".env.example", template);

        EnvironmentFile.Initialize(workspace.Root);

        var envPath = workspace.PathOf(".env");
        Assert.True(File.Exists(envPath));
        var firstContent = File.ReadAllText(envPath);
        Assert.Contains("APP_KEY=base64:", firstContent, StringComparison.Ordinal);
        Assert.DoesNotContain("FILESYSTEM_KEY=change-me", firstContent, StringComparison.Ordinal);

        var loaded = EnvironmentFile.Load(workspace.Root);
        Assert.True(loaded.Raw.TryGetValue("APP_KEY", out var appKey));
        Assert.StartsWith("base64:", appKey, StringComparison.Ordinal);
        Assert.Equal(32, Convert.FromBase64String(appKey[7..]).Length);
        Assert.True(loaded.Raw.TryGetValue("FILESYSTEM_KEY", out var fsKey));
        Assert.Equal(64, fsKey.Length);

        Assert.Throws<IOException>(() => EnvironmentFile.Initialize(workspace.Root));
        Assert.Equal(firstContent, File.ReadAllText(envPath));
    }

    [Fact]
    public async Task BootstrapServiceProviderHttpCodecsSqlResourcesAndContractApplicationWireCleanly()
    {
        using var fixture = new Fixture();
        var arrayOptions = ApplicationOptions.Load(fixture.PathName);
        Assert.Throws<ArgumentNullException>(() => new BootstrapServiceProvider(arrayOptions).Register(null!));

        var arrayServices = new ServiceCollection();
        new BootstrapServiceProvider(arrayOptions).Register(arrayServices);
        await using (var arrayProvider = arrayServices.BuildServiceProvider())
        {
            Assert.Null(arrayProvider.GetService<IThrottleStore>());
            Assert.Null(arrayProvider.GetService<IIdempotencyClaimStore>());
            Assert.Equal(2, arrayProvider.GetServices<IQueueBackend>().Count());
            Assert.NotNull(arrayProvider.GetService<IJwtTokenService>());
        }

        await File.AppendAllTextAsync(fixture.PathName, "\nCACHE_STORE=redis\nREDIS_CONNECTION=127.0.0.1:6379\n", Token);
        var redisOptions = ApplicationOptions.Load(fixture.PathName);
        var redisServices = new ServiceCollection();
        redisServices.AddSingleton<TimeProvider>(new Clock());
        redisServices.AddOptions<HttpOptions>();
        redisServices.AddSingleton<ConnectionMultiplexer>(_ => throw new IOException("No real Redis socket."));
        new BootstrapServiceProvider(redisOptions).Register(redisServices);
        Assert.Contains(redisServices, static d => d.ServiceType == typeof(IThrottleStore));
        Assert.Contains(redisServices, static d => d.ServiceType == typeof(IIdempotencyClaimStore));

        var owner = new IdempotencyOwner("http:claim:k", "fp-123", Guid.NewGuid());
        var pending = HttpIdempotencyCodec.Decode(HttpIdempotencyCodec.Encode(owner, null));
        Assert.Equal("fp-123", pending.Fingerprint);
        Assert.Null(pending.Response);

        var response = new StoredResponse(201, "application/json", "/items/1", Encoding.UTF8.GetBytes("{\"ok\":true}"), false, "30");
        var completed = HttpIdempotencyCodec.Decode(HttpIdempotencyCodec.Encode(owner, response));
        Assert.Equal("fp-123", completed.Fingerprint);
        Assert.NotNull(completed.Response);
        Assert.Equal(201, completed.Response.Status);
        Assert.Equal("/items/1", completed.Response.Location);
        Assert.Equal("30", completed.Response.RetryAfter);
        Assert.Equal("{\"ok\":true}", Encoding.UTF8.GetString(completed.Response.Body.Span));

        var hashA = HttpRedis.Hash("tenant-alpha");
        Assert.Equal(64, hashA.Length);
        Assert.Equal(hashA, HttpRedis.Hash("tenant-alpha"));
        Assert.NotEqual(hashA, HttpRedis.Hash("tenant-beta"));

        Assert.Equal(ExpectedBootstrapSql.Order(StringComparer.Ordinal), HttpPostgres.Files.Single().ListQueries().Order(StringComparer.Ordinal));

        var builderOptions = new ApplicationBuilderOptions();
        Assert.Null(builderOptions.Options);
        Assert.Null(builderOptions.Middleware);
        await using var contractApp = Application.Configure().CreateContract();
        Assert.NotNull(contractApp.Services);
    }

    [Fact]
    public async Task DatabaseCommandDescribeFiltersUnsafeErrorsAndAllowsFrameworkReasons()
    {
        foreach (var state in new[] { "08006", "28P01", "3D000", "53300", "57P01", "55000" })
        {
            var untagged = new PostgresException("secret host detail", "ERROR", "ERROR", state);
            Assert.Null(DatabaseFailureText.Describe(untagged));

            var tagged = new PostgresException("secret host detail", "ERROR", "ERROR", state);
            tagged.Data[MigrationRunner.FailedMigrationKey] = "20270101000000_step.sql";
            Assert.Null(DatabaseFailureText.Describe(tagged));
        }

        var permUntagged = new PostgresException("permission denied for table secret_users", "ERROR", "ERROR", "42501");
        Assert.Equal("Database command failed: 42501", DatabaseFailureText.Describe(permUntagged));

        var permTagged = new PostgresException("permission denied for table secret_users", "ERROR", "ERROR", "42501");
        permTagged.Data[MigrationRunner.FailedMigrationKey] = "20270101000000_priv.sql";
        Assert.Equal("Migration '20270101000000_priv.sql' failed: 42501", DatabaseFailureText.Describe(permTagged));

        var syntaxTagged = new PostgresException("relation \"missing\" does not exist", "ERROR", "ERROR", "42P01");
        syntaxTagged.Data[MigrationRunner.FailedMigrationKey] = "20270101000000_broken.sql";
        Assert.Equal(
            "Migration '20270101000000_broken.sql' failed: 42P01: relation \"missing\" does not exist",
            DatabaseFailureText.Describe(syntaxTagged));

        var taggedTimeout = new NpgsqlException("internal socket timeout detail");
        taggedTimeout.Data[MigrationRunner.FailedMigrationKey] = "20270101000000_slow.sql";
        Assert.Equal("Migration '20270101000000_slow.sql' failed.", DatabaseFailureText.Describe(taggedTimeout));
        Assert.Null(DatabaseFailureText.Describe(new NpgsqlException("internal socket timeout detail")));

        Assert.Null(DatabaseFailureText.Describe(new InvalidOperationException("application seeder detail")));
        Assert.Null(DatabaseFailureText.Describe(new InvalidDataException("application seeder detail")));
        Assert.Null(DatabaseFailureText.Describe(new KeyNotFoundException("application seeder detail")));

        var envError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PostgresMigrations.RunAsync(["db:wipe"], "", "production", cancellationToken: Token));
        Assert.Equal("Requires local or testing environment.", DatabaseFailureText.Describe(envError));

        var stepZeroError = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            PostgresMigrations.RunAsync(["migrate:rollback", "--step=0"], "", "local", cancellationToken: Token));
        Assert.Contains("Step must be a positive integer.", DatabaseFailureText.Describe(stepZeroError), StringComparison.Ordinal);

        var stepTextError = await Assert.ThrowsAsync<ArgumentException>(() =>
            PostgresMigrations.RunAsync(["migrate:rollback", "--step=abc"], "", "local", cancellationToken: Token));
        Assert.Contains("Step must be a positive integer.", DatabaseFailureText.Describe(stepTextError), StringComparison.Ordinal);

        var badNameError = await Assert.ThrowsAsync<ArgumentException>(() =>
            PostgresMigrations.RunAsync(["make:migration", "bad/name"], "", "local", cancellationToken: Token));
        Assert.Contains("Use letters, digits and underscores.", DatabaseFailureText.Describe(badNameError), StringComparison.Ordinal);

        using var workspace = new TempWorkspace("describe-mig-");
        var emptyPath = workspace.WriteFile("20270101000000_empty.sql", "   ");
        var emptyError = Assert.Throws<ArgumentException>(() => MigrationFile.Load(emptyPath));
        Assert.Contains("20270101000000_empty.sql", DatabaseFailureText.Describe(emptyError), StringComparison.Ordinal);

        var badFileCharsPath = workspace.WriteFile("20270101000000_bad-name.sql", "select 1;");
        var badFileCharsError = Assert.Throws<ArgumentException>(() => MigrationFile.Load(badFileCharsPath));
        Assert.Contains("20270101000000_bad-name.sql", DatabaseFailureText.Describe(badFileCharsError), StringComparison.Ordinal);

        var missingDownError = Assert.Throws<InvalidOperationException>(() =>
            MigrationFormatter.EnsureHasDown([new MigrationFile("20270101000000_no_down.sql", "abc", "select 1;", null, false)]));
        Assert.Equal("Migration '20270101000000_no_down.sql' has no Down section.", DatabaseFailureText.Describe(missingDownError));

        var driftError = Assert.Throws<InvalidDataException>(() =>
            MigrationFormatter.Verify([new AppliedMigration("20270101000000_init.sql", "abc", 1)], []));
        Assert.Equal("Migration drift: 20270101000000_init.sql", DatabaseFailureText.Describe(driftError));
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null && !File.Exists(Path.Combine(current.FullName, ".env.example")))
            current = current.Parent;
        return current?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private abstract class AbstractSampleJob : Job
    {
    }

    private sealed class GenericSampleJob<T> : Job
    {
        public T? Value { get; set; }
        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ConcreteSampleJob : Job
    {
        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ConcreteSampleNotification : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Mail];
    }

    private sealed class ConcreteSampleBroadcast : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [new Channel("updates")];
    }

    private sealed class UnrelatedDto
    {
        public string Name { get; set; } = string.Empty;
    }
}
