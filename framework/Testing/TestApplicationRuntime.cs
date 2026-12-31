using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Context;
using Larasharp.Framework.Encryption;
using Larasharp.Framework.Events;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Process;
using Larasharp.Framework.Queue;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;

namespace Larasharp.Framework.Testing;

internal static class TestApplicationRuntime
{
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership transfers to the returned TestApplication.")]
    public static TestApplication BuildDi(TestApplicationBuilder builder)
    {
        var rootPath = Directory.CreateTempSubdirectory("larasharp-test-").FullName;
        var fakes = new TestApplicationFakes();
        ServiceProvider? provider = null;
        try
        {
            var options = LoadOptions(rootPath, builder.Env);
            var services = new ServiceCollection();
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(builder.Env.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)))
                .Build();
            services.AddSingleton<IConfiguration>(configuration);
            services.AddSingleton<IHostEnvironment>(new TestHostEnvironment(rootPath, options.Get<AppOptions>().Name));
            services.AddLogging(logging => logging.ClearProviders());
            RegisterServices(builder, services, options, rootPath, fakes, includeHttpHost: false);
            provider = services.BuildServiceProvider(validateScopes: true);
            ConfigurationServiceProvider.CheckSettings(provider);
            return new TestApplication(rootPath, builder.Clock, provider, fakes, serviceProvider: provider);
        }
        catch
        {
            provider?.Dispose();
            fakes.Dispose();
            TestApplication.DeleteDirectorySafe(rootPath);
            throw;
        }
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership transfers to the returned TestApplication.")]
    public static async Task<TestApplication> BuildHttpAsync(
        TestApplicationBuilder builder,
        CancellationToken cancellationToken)
    {
        var rootPath = Directory.CreateTempSubdirectory("larasharp-test-").FullName;
        var fakes = new TestApplicationFakes();
        WebApplication? webApp = null;
        HttpClient? httpClient = null;
        var started = false;
        try
        {
            var options = LoadOptions(rootPath, builder.Env);
            var webBuilder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ContentRootPath = rootPath,
                EnvironmentName = "Testing",
            });
            webBuilder.Configuration.AddInMemoryCollection(
                builder.Env.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)));
            webBuilder.Logging.ClearProviders();
            webBuilder.WebHost.UseUrls("http://127.0.0.1:0");

            RegisterServices(builder, webBuilder.Services, options, rootPath, fakes, includeHttpHost: true);
            webApp = webBuilder.Build();
            ConfigurationServiceProvider.CheckSettings(webApp.Services, cancellationToken);
            webApp.UseHttpFramework(
                routes: app =>
                {
                    app.MapControllers();
                    if (builder.RouteConfigurer is not null)
                    {
                        var group = app.MapGroup(string.Empty).WithMetadata(new TestEndpointMetadata());
                        builder.RouteConfigurer(group);
                    }
                },
                middleware: app =>
                {
                    TestAuth.Use(app);
                    builder.MiddlewareConfigurer?.Invoke(app);
                });

            await webApp.StartAsync(cancellationToken).ConfigureAwait(false);
            started = true;
            var baseAddress = new Uri(webApp.Urls.Single());
            var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
            httpClient = new HttpClient(handler, disposeHandler: true)
            {
                BaseAddress = baseAddress,
            };
            return new TestApplication(rootPath, builder.Clock, webApp.Services, fakes, webApplication: webApp, httpClient: httpClient);
        }
        catch
        {
            await CleanupHttpAsync(httpClient, webApp, started, fakes, rootPath).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task CleanupHttpAsync(
        HttpClient? httpClient,
        WebApplication? webApp,
        bool started,
        TestApplicationFakes fakes,
        string rootPath)
    {
        try
        {
            httpClient?.Dispose();
            if (webApp is not null)
            {
                try
                {
                    if (started)
                        await webApp.StopAsync().ConfigureAwait(false);
                }
                finally
                {
                    await webApp.DisposeAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            fakes.Dispose();
            TestApplication.DeleteDirectorySafe(rootPath);
        }
    }

    public static Dictionary<string, string> CreateDefaultEnv() => new(StringComparer.Ordinal)
    {
        ["APP_NAME"] = "LarasharpTest",
        ["APP_ENV"] = "testing",
        ["QUEUE_CONNECTION"] = "sync",
        ["CACHE_STORE"] = "array",
        ["FILESYSTEM_DISK"] = "array",
        ["FILESYSTEM_URL"] = "https://localhost/files/",
        ["FILESYSTEM_KEY"] = "change-me",
        ["MAIL_MAILER"] = "array",
        ["NOTIFICATION_TRANSPORT"] = "array",
        ["LOG_CHANNEL"] = "null",
        ["LOG_STACK"] = "null",
        ["LOG_LEVEL"] = "info",
        ["LOG_DAILY_DAYS"] = "14",
        ["RATE_LIMIT_PER_MINUTE"] = "60",
        ["OTEL_ENABLED"] = "false",
        ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://localhost:4317",
        ["BROADCAST_CONNECTION"] = "null",
    };

    private static void RegisterServices(
        TestApplicationBuilder builder,
        IServiceCollection services,
        SettingsStore options,
        string rootPath,
        TestApplicationFakes fakes,
        bool includeHttpHost)
    {
        services.AddSingleton(builder.Clock);
        services.AddSingleton<TimeProvider>(builder.Clock);
        var jobs = new JobRegistry();
        jobs.Add(typeof(QueuedListenerJob), typeof(SendEmailJob), typeof(SendNotificationJob), typeof(BroadcastEventJob));
        services.TryAddSingleton(jobs);
        services.TryAddSingleton(MessageCatalog.Load(rootPath));
        services.TryAddSingleton<Func<IServiceProvider, Func<Task>, Task>>(static (_, run) => run());

        services.AddSingleton(options);
        new FoundationServiceProvider().Register(services);
        new ConfigurationServiceProvider(options).Register(services);
        new ContextServiceProvider().Register(services);
        new EncryptionServiceProvider().Register(services);
        services.AddKeyedSingleton<IHasher>(HashFake.DriverName, static (_, _) => new HashFake());
        if (!builder.Env.ContainsKey("HASH_DRIVER"))
            services.AddSingleton(new DefaultHashDriver(HashFake.DriverName));
        new HashingServiceProvider().Register(services);
        new CacheServiceProvider().Register(services);
        new FilesystemServiceProvider().Register(services);
        new QueueServiceProvider().Register(services);
        services.AddSingleton<Foundation.Contracts.IAtomicStore>(new SharedAtomicStoreFake(builder.Clock));
        new MailServiceProvider().Register(services);
        new NotificationServiceProvider().Register(services);
        new EventServiceProvider().Register(services);
        new BroadcastingServiceProvider().Register(services);
        new ProcessServiceProvider().Register(services);
        new AuthenticationServiceProvider().Register(services);
        new HttpServiceProvider(builder.HttpOptionsConfigurer).Register(services);

        if (includeHttpHost)
        {
            HttpServiceProvider.RegisterPreflight(services);
            TestAuth.Configure(services);
            ConfigureControllers(services, builder.ControllerTypes, builder.ControllerAssemblies);
        }

        foreach (var configure in builder.ServiceConfigurers)
            configure(services);

        fakes.RegisterAll(builder, services, builder.Clock);
    }

    private static void ConfigureControllers(
        IServiceCollection services,
        List<Type> controllerTypes,
        List<Assembly> controllerAssemblies)
    {
        services.AddControllers().ConfigureApplicationPartManager(manager =>
        {
            manager.ApplicationParts.Clear();
            foreach (var assembly in controllerAssemblies)
                manager.ApplicationParts.Add(new AssemblyPart(assembly));
            if (controllerTypes.Count > 0)
            {
                var explicitTypes = controllerTypes.ToArray();
                manager.ApplicationParts.Add(new SelectedControllerPart(explicitTypes));
                manager.FeatureProviders.Add(new SelectedControllerFeatureProvider(explicitTypes));
            }
        });
    }

    private static SettingsStore LoadOptions(string rootPath, Dictionary<string, string> env)
    {
        var envPath = Path.Combine(rootPath, ".env");
        var content = new StringBuilder();
        foreach (var (key, value) in env)
            content.Append(key).Append('=').AppendLine(FormatEnvValue(value));
        FileProtection.WriteOwnerOnly(envPath, content.ToString(), overwrite: true);
        return SettingsStore.Load(envPath);
    }

    private static string FormatEnvValue(string value)
    {
        if (value.Length == 0 || value.IndexOfAny([' ', '\t', '#', '"']) < 0)
            return value;
        return "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    private sealed class TestHostEnvironment(string rootPath, string appName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = appName;
        public string ContentRootPath { get; set; } = rootPath;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class SelectedControllerPart(Type[] types) : ApplicationPart, IApplicationPartTypeProvider
    {
        public override string Name => "TestApplicationControllers";
        public IEnumerable<TypeInfo> Types => types.Select(type => type.GetTypeInfo());
    }

    private sealed class SelectedControllerFeatureProvider(Type[] types) : ControllerFeatureProvider
    {
        private readonly HashSet<Type> allowed = [.. types];
        protected override bool IsController(TypeInfo typeInfo) => allowed.Contains(typeInfo.AsType());
    }

    private sealed class TestEndpointMetadata : IFrameworkEndpointMetadata
    {
        public string Subsystem => "testing";
    }
}
