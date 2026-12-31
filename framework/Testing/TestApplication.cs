using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Testing;

/// <summary>An isolated, self-cleaning test application exposing a controllable clock, fakes, context, and optional HTTP client.</summary>
public sealed class TestApplication : IAsyncDisposable, IDisposable
{
    private readonly ServiceProvider? serviceProvider;
    private readonly WebApplication? webApplication;
    private readonly HttpClient? httpClient;
    private readonly TestClient? client;
    private readonly TestApplicationFakes fakes;
    private int disposed;

    internal TestApplication(
        string rootPath,
        Clock clock,
        IServiceProvider services,
        TestApplicationFakes fakes,
        ServiceProvider? serviceProvider = null,
        WebApplication? webApplication = null,
        HttpClient? httpClient = null)
    {
        RootPath = rootPath;
        Clock = clock;
        Services = services;
        this.fakes = fakes;
        this.serviceProvider = serviceProvider;
        this.webApplication = webApplication;
        this.httpClient = httpClient;
        fakes.Events?.Bind(services);
        client = httpClient is null ? null : new TestClient(httpClient, services);
    }

    /// <summary>Creates a fluent builder for a new isolated test application.</summary>
    public static TestApplicationBuilder Create() => new();

    /// <summary>Gets the isolated temporary content root path cleaned up on disposal.</summary>
    public string RootPath { get; }

    /// <summary>Gets the controllable application clock registered in DI as <see cref="Clock"/> and <see cref="TimeProvider"/>.</summary>
    public Clock Clock { get; }

    /// <summary>Gets the root service provider for the built application.</summary>
    public IServiceProvider Services { get; }

    /// <summary>Gets the execution-scoped <see cref="IContextRepository"/> registered in DI.</summary>
    public IContextRepository Context => Services.GetRequiredService<IContextRepository>();

    /// <summary>Gets the default <see cref="TestClient"/> for an HTTP test application built with <see cref="TestApplicationBuilder.BuildHttpAsync"/>.</summary>
    public TestClient Client => client
        ?? throw new InvalidOperationException("HTTP client is only available when the application is built with BuildHttpAsync().");

    /// <summary>Gets the registered <see cref="QueueFake"/>.</summary>
    public QueueFake Queue => RequireFake(fakes.Queue, nameof(TestApplicationBuilder.FakeQueue));

    /// <summary>Gets the registered <see cref="MailFake"/>.</summary>
    public MailFake Mail => RequireFake(fakes.Mail, nameof(TestApplicationBuilder.FakeMail));

    /// <summary>Gets the registered <see cref="NotificationFake"/>.</summary>
    public NotificationFake Notifications => RequireFake(fakes.Notifications, nameof(TestApplicationBuilder.FakeNotifications));

    /// <summary>Gets the registered <see cref="EventFake"/>.</summary>
    public EventFake Events => RequireFake(fakes.Events, nameof(TestApplicationBuilder.FakeEvents));

    /// <summary>Gets the registered <see cref="BroadcastFake"/>.</summary>
    public BroadcastFake Broadcast => RequireFake(fakes.Broadcast, nameof(TestApplicationBuilder.FakeBroadcast));

    /// <summary>Gets the registered <see cref="CacheFake"/>.</summary>
    public CacheFake Cache => RequireFake(fakes.Cache, nameof(TestApplicationBuilder.FakeCache));

    /// <summary>Gets the registered <see cref="FilesystemFake"/>.</summary>
    public FilesystemFake Storage => RequireFake(fakes.Storage, nameof(TestApplicationBuilder.FakeStorage));

    /// <summary>Gets the registered <see cref="FakeHttpClient"/>.</summary>
    public FakeHttpClient Http => RequireFake(fakes.Http, nameof(TestApplicationBuilder.FakeHttp));

    /// <summary>Gets the registered <see cref="ProcessFake"/>.</summary>
    public ProcessFake Process => RequireFake(fakes.Process, nameof(TestApplicationBuilder.FakeProcess));

    /// <summary>Freezes <see cref="Clock"/> at <paramref name="instant"/>.</summary>
    public void Freeze(DateTimeOffset instant) => Clock.Freeze(instant);

    /// <summary>Advances or shifts <see cref="Clock"/> by <paramref name="offset"/>.</summary>
    public void Travel(TimeSpan offset) => Clock.Travel(offset);

    /// <summary>Creates a fresh <see cref="TestClient"/> bound to the running HTTP test server.</summary>
    public TestClient CreateClient() => httpClient is null
        ? throw new InvalidOperationException("HTTP client is only available when the application is built with BuildHttpAsync().")
        : new TestClient(httpClient, Services);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        try
        {
            await DisposeCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            DeleteDirectorySafe(RootPath);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
            return;

        try
        {
            DisposeCore();
        }
        finally
        {
            DeleteDirectorySafe(RootPath);
        }
    }

    private async ValueTask DisposeCoreAsync()
    {
        try
        {
            Services.GetService<IContextRepository>()?.Flush();
        }
        finally
        {
            try
            {
                httpClient?.Dispose();
            }
            finally
            {
                await DisposeHostsAsync().ConfigureAwait(false);
            }
        }
    }

    private async ValueTask DisposeHostsAsync()
    {
        try
        {
            if (webApplication is not null)
                await StopAndDisposeWebAsync(webApplication).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (serviceProvider is not null)
                    await serviceProvider.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                fakes.Dispose();
            }
        }
    }

    private static async ValueTask StopAndDisposeWebAsync(WebApplication app)
    {
        try
        {
            await app.StopAsync().ConfigureAwait(false);
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void DisposeCore()
    {
        try
        {
            Services.GetService<IContextRepository>()?.Flush();
        }
        finally
        {
            try
            {
                httpClient?.Dispose();
            }
            finally
            {
                DisposeHosts();
            }
        }
    }

    private void DisposeHosts()
    {
        try
        {
            if (webApplication is not null)
                StopAndDisposeWeb(webApplication);
        }
        finally
        {
            try
            {
                serviceProvider?.Dispose();
            }
            finally
            {
                fakes.Dispose();
            }
        }
    }

    private static void StopAndDisposeWeb(WebApplication app)
    {
        try
        {
            app.StopAsync().GetAwaiter().GetResult();
        }
        finally
        {
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static TFake RequireFake<TFake>(TFake? fake, string builderMethod)
        where TFake : class =>
        fake ?? throw new InvalidOperationException(
            $"Fake '{typeof(TFake).Name}' is not enabled. Call {builderMethod}() on TestApplication.Create() before building.");

    internal static void DeleteDirectorySafe(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
