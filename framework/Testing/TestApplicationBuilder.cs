using System.Reflection;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Bootstrap;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Testing;

/// <summary>Fluent builder for isolated <see cref="TestApplication"/> instances supporting DI-only and full HTTP tests.</summary>
public sealed class TestApplicationBuilder
{
    internal Clock Clock { get; } = new();
    internal Dictionary<string, string> Env { get; } = TestApplicationRuntime.CreateDefaultEnv();
    internal List<Action<IServiceCollection>> ServiceConfigurers { get; } = [];
    internal List<Type> ControllerTypes { get; } = [];
    internal List<Assembly> ControllerAssemblies { get; } = [];
    internal Action<HttpOptions>? HttpOptionsConfigurer { get; private set; }
    internal Action<IApplicationBuilder>? MiddlewareConfigurer { get; private set; }
    internal Action<IEndpointRouteBuilder>? RouteConfigurer { get; private set; }
    internal bool FakeQueueEnabled { get; private set; }
    internal JobRegistry? QueueRegistry { get; private set; }
    internal bool FakeMailEnabled { get; private set; }
    internal bool FakeNotificationsEnabled { get; private set; }
    internal bool FakeEventsEnabled { get; private set; }
    internal Type[] FakeEventTypes { get; private set; } = [];
    internal bool FakeBroadcastEnabled { get; private set; }
    internal bool FakeCacheEnabled { get; private set; }
    internal bool FakeStorageEnabled { get; private set; }
    internal bool FakeHttpEnabled { get; private set; }
    internal Action<FakeHttpClient>? ConfigureHttpFake { get; private set; }
    internal bool FakeProcessEnabled { get; private set; }
    internal Action<ProcessFake>? ConfigureProcessFake { get; private set; }

    internal TestApplicationBuilder()
    {
        Clock.Freeze();
    }

    /// <summary>Sets or overrides an environment variable used to build <see cref="Configuration.ApplicationOptions"/> and <see cref="IConfiguration"/>.</summary>
    public TestApplicationBuilder WithEnv(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        if (key.AsSpan().IndexOfAny('\r', '\n', '=') >= 0)
            throw new ArgumentException("Environment variable key must not contain newlines or '='.", nameof(key));
        if (value.AsSpan().IndexOfAny('\r', '\n') >= 0)
            throw new ArgumentException("Environment variable value must not contain newlines.", nameof(value));
        Env[key] = value;
        return this;
    }

    /// <summary>Freezes the application clock at <paramref name="instant"/>.</summary>
    public TestApplicationBuilder Freeze(DateTimeOffset instant)
    {
        Clock.Freeze(instant);
        return this;
    }

    /// <summary>Shifts the application clock by <paramref name="offset"/>.</summary>
    public TestApplicationBuilder Travel(TimeSpan offset)
    {
        Clock.Travel(offset);
        return this;
    }

    /// <summary>Registers additional application services or overrides.</summary>
    public TestApplicationBuilder ConfigureServices(Action<IServiceCollection> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ServiceConfigurers.Add(configure);
        return this;
    }

    /// <summary>Configures <see cref="HttpOptions"/> when building an HTTP test application.</summary>
    public TestApplicationBuilder ConfigureHttp(Action<HttpOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        HttpOptionsConfigurer += configure;
        return this;
    }

    /// <summary>Registers additional HTTP middleware inside <see cref="HttpKernel.UseHttpFramework"/>.</summary>
    public TestApplicationBuilder ConfigureMiddleware(Action<IApplicationBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        MiddlewareConfigurer += configure;
        return this;
    }

    /// <summary>Maps additional HTTP endpoints inside <see cref="HttpKernel.UseHttpFramework"/>.</summary>
    public TestApplicationBuilder MapRoutes(Action<IEndpointRouteBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        RouteConfigurer += configure;
        return this;
    }

    /// <summary>Registers specific controller types for HTTP tests.</summary>
    public TestApplicationBuilder AddControllers(params Type[] types)
    {
        ArgumentNullException.ThrowIfNull(types);
        if (types.Any(type => type is null))
            throw new ArgumentException("Controller types must not be null.", nameof(types));
        ControllerTypes.AddRange(types);
        return this;
    }

    /// <summary>Registers controller assemblies for HTTP tests.</summary>
    public TestApplicationBuilder AddControllers(params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        if (assemblies.Any(assembly => assembly is null))
            throw new ArgumentException("Controller assemblies must not be null.", nameof(assemblies));
        ControllerAssemblies.AddRange(assemblies);
        return this;
    }

    /// <summary>Enables <see cref="QueueFake"/> in DI.</summary>
    public TestApplicationBuilder FakeQueue(JobRegistry? registry = null)
    {
        FakeQueueEnabled = true;
        QueueRegistry = registry;
        return this;
    }

    /// <summary>Enables <see cref="MailFake"/> in DI.</summary>
    public TestApplicationBuilder FakeMail()
    {
        FakeMailEnabled = true;
        return this;
    }

    /// <summary>Enables <see cref="NotificationFake"/> in DI.</summary>
    public TestApplicationBuilder FakeNotifications()
    {
        FakeNotificationsEnabled = true;
        return this;
    }

    /// <summary>Enables <see cref="EventFake"/> in DI, optionally restricting faking to <paramref name="only"/>.</summary>
    public TestApplicationBuilder FakeEvents(params Type[] only)
    {
        ArgumentNullException.ThrowIfNull(only);
        FakeEventsEnabled = true;
        FakeEventTypes = only;
        return this;
    }

    /// <summary>Enables <see cref="BroadcastFake"/> in DI.</summary>
    public TestApplicationBuilder FakeBroadcast()
    {
        FakeBroadcastEnabled = true;
        return this;
    }

    /// <summary>Enables <see cref="CacheFake"/> in DI.</summary>
    public TestApplicationBuilder FakeCache()
    {
        FakeCacheEnabled = true;
        return this;
    }

    /// <summary>Enables <see cref="FilesystemFake"/> in DI.</summary>
    public TestApplicationBuilder FakeStorage()
    {
        FakeStorageEnabled = true;
        return this;
    }

    /// <summary>Enables <see cref="FakeHttpClient"/> in DI with an optional configuration callback.</summary>
    public TestApplicationBuilder FakeHttp(Action<FakeHttpClient>? configure = null)
    {
        FakeHttpEnabled = true;
        if (configure is not null)
            ConfigureHttpFake += configure;
        return this;
    }

    /// <summary>Enables <see cref="ProcessFake"/> in DI with an optional configuration callback.</summary>
    public TestApplicationBuilder FakeProcess(Action<ProcessFake>? configure = null)
    {
        FakeProcessEnabled = true;
        if (configure is not null)
            ConfigureProcessFake += configure;
        return this;
    }

    /// <summary>Builds a lightweight DI-only <see cref="TestApplication"/> without starting an HTTP server.</summary>
    public TestApplication Build() => TestApplicationRuntime.BuildDi(this);

    /// <summary>Builds and starts an isolated loopback HTTP <see cref="TestApplication"/> with <see cref="TestClient"/> and <see cref="TestAuth"/>.</summary>
    public Task<TestApplication> BuildHttpAsync(CancellationToken cancellationToken = default) =>
        TestApplicationRuntime.BuildHttpAsync(this, cancellationToken);
}
