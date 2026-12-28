using Larasharp.App.Bootstrap;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Clients;
using Larasharp.Framework.OAuth.Contracts;
using Larasharp.Framework.OAuth.Tokens;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Npgsql;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Xunit;

namespace Larasharp.Tests.Support.OAuth;

/// <summary>Runs an application with the OAuth package on a real port, with SQLite or PostgreSQL.</summary>
internal sealed class OAuthTestApp : IAsyncDisposable
{
    private const string DatabaseFile = "oauth.sqlite";
    internal const string Issuer = "https://auth.example.com";
    internal const string Api = "https://auth.example.com/api";
    internal const string Files = "https://auth.example.com/files";
    internal const string Consent = "https://app.example.com/consent";

    private static readonly Lazy<string> SharedKey = new(() => SigningKeys.Generate());
    private static readonly Lazy<Task<byte[]>> SharedDatabase = new(BuildDatabaseAsync);
    private readonly TempWorkspace workspace;

    private OAuthTestApp(TempWorkspace workspace, WebApplication web, TestClient http, ManualTime time, StubMetadataHandler metadata)
    {
        this.workspace = workspace;
        Web = web;
        Http = http;
        Time = time;
        Metadata = metadata;
    }

    internal static string PublicKey => SigningKeys.PublicKeyOf(SharedKey.Value);

    internal static CancellationToken Token => TestContext.Current.CancellationToken;

    internal WebApplication Web { get; }

    internal string Root => workspace.Root;

    internal TestClient Http { get; }

    internal ManualTime Time { get; }

    internal StubMetadataHandler Metadata { get; }

    internal static async Task<OAuthTestApp> StartAsync(
        Action<OAuthOptions>? configure = null, string? postgres = null, string? environment = null, bool isInstalled = false,
        IServiceProviderModule[]? modules = null, Action<IEndpointRouteBuilder>? routes = null)
    {
        var workspace = new TempWorkspace("oauth-");
        var time = new ManualTime();
        var metadata = new StubMetadataHandler();
        workspace.WriteOwnerOnly(".env", Environment(workspace, postgres) + environment);
        if (postgres is null)
            await File.WriteAllBytesAsync(workspace.PathOf(DatabaseFile), await SharedDatabase.Value.ConfigureAwait(false), Token).ConfigureAwait(false);
        else if (!isInstalled)
            await InstallWithStarterMigrationsAsync(workspace).ConfigureAwait(false);
        var web = Define(configure, modules, routes).CreateWeb(
            ["--urls", "http://127.0.0.1:0", "--Logging:Console:LogLevel:Default=None"],
            new ApplicationBuilderOptions
            {
                Services = services => AddServices(services, time, metadata),
                Middleware = pipeline => TestAuth.Use(pipeline),
            },
            workspace.Root);
        var http = await web.StartTestClientAsync(Token).ConfigureAwait(false);
        return new OAuthTestApp(workspace, web, http, time, metadata);
    }

    /// <summary>Runs one console command of an application that uses the OAuth package.</summary>
    internal static async Task<(int ExitCode, string Output)> ConsoleAsync(string root, params string[] arguments)
    {
        var output = new StringWriter();
        await using var lifetime = output.ConfigureAwait(false);
        var exitCode = await Define().CreateConsole(root).RunAsync(arguments, output, output, input: null, Token).ConfigureAwait(false);
        return (exitCode, output.ToString());
    }

    internal async Task<T> UseAsync<TService, T>(Func<TService, Task<T>> action)
        where TService : notnull
    {
        var scope = Web.Services.CreateAsyncScope();
        await using var lifetime = scope.ConfigureAwait(false);
        return await action(scope.ServiceProvider.GetRequiredService<TService>()).ConfigureAwait(false);
    }

    internal Task<CreatedOAuthClient> CreateClientAsync(NewOAuthClient client) =>
        UseAsync<IOAuthClients, CreatedOAuthClient>(clients => clients.CreateAsync(client, Token));

    /// <summary>Creates a client that acts for itself and returns its ID and secret.</summary>
    internal async Task<(string Id, string Secret)> CreateServiceClientAsync()
    {
        var created = await CreateClientAsync(new NewOAuthClient("Worker")
        {
            GrantTypes = [OAuthGrantTypes.ClientCredentials],
            Scopes = ["orders:read"],
        }).ConfigureAwait(false);
        return (created.Client.Id, created.Secret!.Reveal());
    }

    /// <summary>Creates a public client with one HTTPS redirect URI.</summary>
    internal async Task<string> CreatePublicClientAsync() =>
        (await CreateClientAsync(new NewOAuthClient("Reports")
        {
            IsConfidential = false,
            RedirectUris = [OAuthBrowser.Callback],
        }).ConfigureAwait(false)).Client.Id;

    public async ValueTask DisposeAsync()
    {
        await Web.DisposeAsync().ConfigureAwait(false);
        workspace.Dispose();
    }

    internal static ApplicationDefinition Define(
        Action<OAuthOptions>? configure = null, IServiceProviderModule[]? modules = null, Action<IEndpointRouteBuilder>? routes = null) =>
        ApplicationDefinition.Create(typeof(Application).Assembly).WithPackages(Packages.All)
            .WithConfig(settings => settings.Change<OAuthOptions>((options, _) =>
            {
                options.RequestsPerMinute = 10_000;
                options.RegistrationsPerMinute = 10_000;
                options.Scope("orders:read", "Read your orders");
                options.Scope("orders:write", "Change your orders");
                options.Resource(Api, new Uri("https://auth.example.com/.well-known/oauth-protected-resource/api"));
                options.Resource(Files);
                configure?.Invoke(options);
                return options;
            }))
            .WithProviders(() => [new OAuthServiceProvider(), .. modules ?? []])
            .WithRouting(api: web =>
            {
                web.MapControllers();
                web.MapOAuth();
                routes?.Invoke(web);
            });

    internal static string DatabaseEnvironment(TempWorkspace workspace) =>
        Environment(workspace, postgres: null, journalMode: "DELETE");

    private static async Task<byte[]> BuildDatabaseAsync()
    {
        using var workspace = new TempWorkspace("oauth-");
        workspace.WriteOwnerOnly(".env", DatabaseEnvironment(workspace));
        await InstallAsync(workspace).ConfigureAwait(false);
        return await File.ReadAllBytesAsync(workspace.PathOf(DatabaseFile)).ConfigureAwait(false);
    }

    private static Task InstallWithStarterMigrationsAsync(TempWorkspace workspace)
    {
        var target = Directory.CreateDirectory(workspace.PathOf("database/migrations/pgsql")).FullName;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "database", "migrations", "pgsql"), "*.sql"))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        return InstallAsync(workspace);
    }

    private static async Task InstallAsync(TempWorkspace workspace)
    {
        foreach (var command in new[] { "oauth:install", "migrate" })
        {
            var (exitCode, output) = await ConsoleAsync(workspace.Root, command).ConfigureAwait(false);
            Assert.True(exitCode == 0, output);
        }
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The host disposes the fetcher.")]
    private static void AddServices(IServiceCollection services, ManualTime time, StubMetadataHandler metadata)
    {
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton(_ => new ClientMetadataFetcher(metadata, time));
        services.AddSingleton(new JwtOptions { SigningKey = JwtSigningKey.FromSymmetric(JourneyState.JwtSecret) });
        new JwtAuthenticationServiceProvider().Register(services);
        TestAuth.Configure(services);
        services.Configure<HttpOptions>(options =>
            options.ForwardedHeaders = forwarded => forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedPrefix | ForwardedHeaders.XForwardedFor);
        services.AddTransient(_ => new OAuthOrdersController());
        TestRoutes.Controllers(typeof(OAuthOrdersController))(services);
    }

    internal static string Environment(TempWorkspace workspace, string? postgres, string journalMode = "WAL")
    {
        var sample = File.ReadAllText(Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), ".env.example"));
        var lines = sample + $"""


            APP_ENV=testing
            APP_NAME=OAuth
            APP_KEY=base64:{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}
            APP_URL={Issuer}
            OAUTH_CONSENT_URL={Consent}
            OAUTH_PRIVATE_KEY={SharedKey.Value}
            QUEUE_CONNECTION=sync
            CACHE_STORE=array
            FILESYSTEM_DISK=local
            LOG_CHANNEL=null
            MAIL_MAILER=log
            RATE_LIMIT_PER_MINUTE=10000
            OTEL_ENABLED=false

            """;
        if (postgres is null)
            return lines + $"DB_CONNECTION=sqlite\nDB_DATABASE={workspace.PathOf(DatabaseFile)}\nDB_JOURNAL_MODE={journalMode}\nDB_BUSY_TIMEOUT=10000\n";
        var settings = new NpgsqlConnectionStringBuilder(postgres);
        return lines + $"DB_HOST={settings.Host}\nDB_PORT={settings.Port}\nDB_DATABASE={settings.Database}\n"
            + $"DB_USERNAME={settings.Username}\nDB_PASSWORD={settings.Password}\n";
    }
}
