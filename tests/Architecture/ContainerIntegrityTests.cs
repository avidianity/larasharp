using System.Security.Cryptography;
using Larasharp.App.Bootstrap;
using Larasharp.App.Config;
using Larasharp.App.Routes;
using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Authorization.Contracts;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Process.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Telemetry;
using Larasharp.Framework.Validation;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Larasharp.Tests.Architecture;

public sealed class ContainerIntegrityTests
{
    private static readonly ServiceProviderOptions StrictValidation = new()
    {
        ValidateScopes = true,
        ValidateOnBuild = true,
    };

    [Fact]
    public Task DefaultLocalHttpStackPassesFullDiValidationAndResolvesCoreContracts()
    {
        var env = CreateBaseEnv(
            "CACHE_STORE=array",
            "QUEUE_CONNECTION=sync",
            "FILESYSTEM_DISK=local",
            "MAIL_MAILER=log",
            "BROADCAST_CONNECTION=null",
            "AUTH_GUARD=null");

        return RunValidatedHttpStackAsync(env, expectDatabase: false, expectRedis: false, services =>
        {
            Assert.IsType<NullBroadcastDriver>(services.GetRequiredService<IBroadcastDriver>());
            Assert.IsType<LogMailTransport>(services.GetRequiredService<IMailTransport>());
        });
    }

    [Fact]
    public Task JwtWebSocketDatabaseAndRedisHttpStackPassesFullDiValidation()
    {
        var jwtSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var wsSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        var dbPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        var env = CreateBaseEnv(
            "AUTH_GUARD=jwt",
            $"JWT_SECRET={jwtSecret}",
            "BROADCAST_CONNECTION=websocket",
            $"BROADCAST_WEBSOCKET_APP_SECRET={wsSecret}",
            $"DB_PASSWORD={dbPassword}",
            "REDIS_CONNECTION=127.0.0.1:6379,abortConnect=false,connectTimeout=100",
            "CACHE_STORE=array",
            "QUEUE_CONNECTION=sync",
            "MAIL_MAILER=array",
            "NOTIFICATION_TRANSPORT=array");

        return RunValidatedHttpStackAsync(env, expectDatabase: true, expectRedis: true, services =>
        {
            Assert.IsType<WebSocketBroadcastDriver>(services.GetRequiredService<IBroadcastDriver>());
            Assert.IsType<ArrayMailTransport>(services.GetRequiredService<IMailTransport>());
            Assert.Equal("jwt", services.GetRequiredService<IAuthManager>().Guard().Name);
        });
    }

    [Fact]
    public Task SqliteHttpStackPassesFullDiValidationWithDefaultStores()
    {
        var env = CreateBaseEnv(
            "DB_CONNECTION=sqlite",
            "DB_DATABASE=:memory:",
            "CACHE_STORE=array",
            "QUEUE_CONNECTION=sync",
            "MAIL_MAILER=array",
            "NOTIFICATION_TRANSPORT=array");

        return RunValidatedHttpStackAsync(env, expectDatabase: true, expectRedis: false, services =>
        {
            var connection = services.GetRequiredService<IDatabaseConnection>();
            Assert.Equal("sqlite", connection.Driver.Name);
        });
    }

    [Fact]
    public Task PusherMailRotationAndEncryptionKeysHttpStackPassesFullDiValidation()
    {
        var currentKeyBytes = RandomNumberGenerator.GetBytes(32);
        var previousKeyBytes = RandomNumberGenerator.GetBytes(32);
        var currentKey = "base64:" + Convert.ToBase64String(currentKeyBytes);
        var previousKey = "base64:" + Convert.ToBase64String(previousKeyBytes);
        var pusherSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        var sendGridKey = "test-sg-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        var env = CreateBaseEnv(
            $"APP_KEY={currentKey}",
            $"APP_PREVIOUS_KEYS={previousKey}",
            "BROADCAST_CONNECTION=pusher",
            "PUSHER_APP_ID=100001",
            "PUSHER_APP_KEY=test-pusher-key",
            $"PUSHER_APP_SECRET={pusherSecret}",
            "MAIL_MAILER=failover",
            "MAIL_FAILOVER_MAILERS=smtp,sendgrid",
            "MAIL_FROM_ADDRESS=noreply@example.test",
            "MAIL_HOST=localhost",
            "MAIL_PORT=587",
            "MAIL_STARTTLS=true",
            $"SENDGRID_API_KEY={sendGridKey}",
            "OTEL_ENABLED=false");

        return RunValidatedHttpStackAsync(env, expectDatabase: false, expectRedis: false, services =>
        {
            Assert.IsType<PusherBroadcastDriver>(services.GetRequiredService<IBroadcastDriver>());
            Assert.IsType<FailoverMailTransport>(services.GetRequiredService<IMailTransport>());
            var mailManager = services.GetRequiredService<IMailManager>();
            Assert.IsType<SmtpMailTransport>(mailManager.Mailer("smtp"));
            Assert.IsType<SendGridMailTransport>(mailManager.Mailer("sendgrid"));
            var encrypter = services.GetRequiredService<IEncrypter>();
            Assert.Equal("integrity-check", encrypter.DecryptString(encrypter.EncryptString("integrity-check")));
            var legacyPayload = new Encrypter(previousKeyBytes).EncryptString("rotated-secret");
            Assert.Equal("rotated-secret", encrypter.DecryptString(legacyPayload));
        });
    }

    private static async Task RunValidatedHttpStackAsync(
        string env,
        bool expectDatabase,
        bool expectRedis,
        Action<IServiceProvider> assert)
    {
        using var workspace = new TempWorkspace();
        workspace.WriteOwnerOnly(".env", env);

        var app = BuildValidatedHttpApplication(workspace.Root);
        await using (app.ConfigureAwait(false))
        {
            var token = TestContext.Current.CancellationToken;
            await app.StartAsync(token).ConfigureAwait(false);
            try
            {
                using var scope = app.Services.CreateScope();
                var services = scope.ServiceProvider;
                await FrameworkProviders.BindAsync(services, () =>
                {
                    AssertCoreContracts(services, expectHttp: true, expectDatabase: expectDatabase, expectRedis: expectRedis);
                    assert(services);
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
            }
            finally
            {
                await app.StopAsync(token).ConfigureAwait(false);
            }
        }
    }

    [Fact]
    public async Task ConsoleHostAndDirectServiceCollectionPassFullDiValidation()
    {
        using var workspace = new TempWorkspace();
        var dbPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        workspace.WriteOwnerOnly(".env", CreateBaseEnv($"DB_PASSWORD={dbPassword}"));

        var definition = Application.Configure();
        var options = definition.LoadConfiguration(workspace.Root);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = options.App.Environment,
            ContentRootPath = workspace.Root,
        });
        builder.ConfigureContainer(new DefaultServiceProviderFactory(StrictValidation));
        FrameworkProviders.Register(builder.Services, options, definition, [new ConsoleServiceProvider(definition.ApplicationAssembly)]);
        builder.Services.AddSingleton<Action<ExceptionConfiguration>>(Application.ConfigureExceptions);

        using var host = builder.Build();
        var token = TestContext.Current.CancellationToken;
        await host.StartAsync(token);
        try
        {
            using var scope = host.Services.CreateScope();
            AssertCoreContracts(scope.ServiceProvider, expectHttp: false, expectDatabase: true, expectRedis: false);
        }
        finally
        {
            await host.StopAsync(token);
        }

        // Also verify real ConsoleHost.RunAsync and standalone ServiceCollection graph.
        var exitCode = await definition.RunConsoleHostAsync(workspace.Root, (services, _) =>
        {
            AssertCoreContracts(services, expectHttp: false, expectDatabase: true, expectRedis: false);
            return Task.FromResult(CommandExitCodes.Success);
        }, token);
        Assert.Equal(CommandExitCodes.Success, exitCode);

        var standalone = new ServiceCollection();
        standalone.AddSingleton<IHostEnvironment>(new StaticHostEnvironment(workspace.Root, options.App.Environment));
        FrameworkProviders.Register(standalone, options, definition, [new ConsoleServiceProvider(definition.ApplicationAssembly)]);
        standalone.AddSingleton<Action<ExceptionConfiguration>>(Application.ConfigureExceptions);
        await using var provider = standalone.BuildServiceProvider(StrictValidation);
        using var standaloneScope = provider.CreateScope();
        AssertCoreContracts(standaloneScope.ServiceProvider, expectHttp: false, expectDatabase: true, expectRedis: false);
    }

    private static WebApplication BuildValidatedHttpApplication(string root)
    {
        var definition = Application.Configure();
        var configuration = definition.LoadConfiguration(root);
        var assembly = definition.ApplicationAssembly;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = ["--Logging:Console:LogLevel:Default=None"],
            ContentRootPath = root,
            ApplicationName = assembly.GetName().Name,
            EnvironmentName = configuration.App.Environment,
        });
        builder.Host.UseDefaultServiceProvider(options =>
        {
            options.ValidateScopes = true;
            options.ValidateOnBuild = true;
        });

        var services = builder.Services;
        var document = OpenApiConfig.Document;
        List<IServiceProviderModule> providers =
        [
            new ValidationServiceProvider(assembly),
            new HttpServiceProvider(null),
            new ConsoleServiceProvider(assembly),
        ];
        if (document.RegisterInHttpHost)
            providers.Add(new OpenApiServiceProvider(document));

        FrameworkProviders.Register(services, configuration, definition, providers);
        services.AddSingleton<Action<ExceptionConfiguration>>(Application.ConfigureExceptions);
        services.Configure<HttpOptions>(http => AppConfig.ConfigureHttp(http, configuration));
        HttpServiceProvider.RegisterPreflight(services);

        var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        return app.UseHttpFramework(ApiRoutes.Map, Application.ConfigureMiddleware, null, FrameworkProviders.BindAsync);
    }

    private static void AssertCoreContracts(
        IServiceProvider services,
        bool expectHttp,
        bool expectDatabase,
        bool expectRedis)
    {
        var appServices = services.GetRequiredService<ApplicationServices>();
        Assert.NotNull(appServices.Config);
        Assert.NotNull(appServices.Clock);
        Assert.NotNull(appServices.Context);
        Assert.NotNull(appServices.Log);
        Assert.NotNull(appServices.Cache);
        Assert.NotNull(appServices.Queue);
        Assert.NotNull(appServices.Storage);
        Assert.NotNull(appServices.Mail);
        Assert.NotNull(appServices.Notify);
        Assert.NotNull(appServices.Event);
        Assert.NotNull(appServices.Broadcast);
        Assert.NotNull(appServices.Crypt);
        Assert.NotNull(appServices.Hash);
        Assert.NotNull(appServices.Auth);
        Assert.NotNull(appServices.Process);

        Assert.NotNull(services.GetRequiredService<IAuthManager>());
        Assert.NotNull(services.GetRequiredService<ITokenRevocationStore>());
        Assert.NotNull(services.GetRequiredService<IGate>());
        Assert.NotNull(services.GetRequiredService<IContextRepository>());
        Assert.NotNull(services.GetRequiredService<IProcessFactory>());
        Assert.NotNull(services.GetRequiredService<IEncrypter>());
        Assert.NotNull(services.GetRequiredService<IHashManager>());
        Assert.NotNull(services.GetRequiredService<CacheStore>());
        Assert.NotNull(services.GetRequiredService<StorageDisk>());
        Assert.NotNull(services.GetRequiredService<IAtomicStore>());
        Assert.NotNull(services.GetRequiredService<QueueManager>());
        Assert.NotNull(services.GetRequiredService<IEventDispatcher>());
        Assert.NotNull(services.GetRequiredService<IBroadcaster>());
        Assert.NotNull(services.GetRequiredService<IMailManager>());
        Assert.NotNull(services.GetRequiredService<IMailTransport>());
        Assert.NotNull(services.GetRequiredService<INotifier>());
        Assert.NotNull(services.GetRequiredService<Notifier>());
        Assert.NotNull(services.GetRequiredService<ICommandDispatcher>());
        Assert.NotNull(services.GetRequiredService<ILogger<ContainerIntegrityTests>>());
        Assert.NotNull(services.GetRequiredService<IStructuredLog>());
        Assert.NotNull(services.GetRequiredService<IApplicationExceptionHandler>());
        Assert.NotNull(services.GetRequiredService<TimeProvider>());
        Assert.NotNull(services.GetRequiredService<Clock>());
        Assert.NotNull(services.GetRequiredService<TelemetryProvider>());

        if (expectHttp)
        {
            Assert.NotNull(services.GetRequiredService<ISignedUrlGenerator>());
            Assert.NotNull(services.GetRequiredService<ICookieJar>());
        }

        if (expectDatabase)
        {
            Assert.NotNull(services.GetRequiredService<IDatabaseManager>());
            Assert.NotNull(appServices.Database);
        }

        if (expectRedis)
            Assert.NotNull(services.GetRequiredService<IRedisManager>());
    }

    private static string CreateBaseEnv(params string[] overrides)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["APP_ENV"] = "local",
            ["APP_NAME"] = "Larasharp",
            ["DB_HOST"] = "localhost",
            ["DB_PORT"] = "5432",
            ["DB_DATABASE"] = "larasharp",
            ["DB_USERNAME"] = "larasharp",
            ["DB_PASSWORD"] = "change-me",
            ["QUEUE_CONNECTION"] = "sync",
            ["CACHE_STORE"] = "array",
            ["FILESYSTEM_DISK"] = "local",
            ["FILESYSTEM_URL"] = "https://localhost/files/",
            ["FILESYSTEM_KEY"] = "change-me",
            ["LOG_CHANNEL"] = "null",
            ["LOG_STACK"] = "daily",
            ["LOG_LEVEL"] = "info",
            ["LOG_DAILY_DAYS"] = "14",
            ["MAIL_MAILER"] = "log",
            ["RATE_LIMIT_PER_MINUTE"] = "60",
            ["OTEL_ENABLED"] = "false",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://localhost:4317",
        };
        foreach (var entry in overrides)
        {
            var separator = entry.IndexOf('=', StringComparison.Ordinal);
            values[entry[..separator]] = entry[(separator + 1)..];
        }
        return string.Join('\n', values.Select(pair => $"{pair.Key}={pair.Value}")) + "\n";
    }

    private sealed class StaticHostEnvironment(string root, string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Larasharp.Tests";
        public string ContentRootPath { get; set; } = root;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
