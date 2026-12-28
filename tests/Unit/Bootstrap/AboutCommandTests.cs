using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Http;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Larasharp.Tests.Unit.Bootstrap;

/// <summary>The command describes the application. It must not start it, and it must not show a secret.</summary>
public sealed partial class AboutCommandTests : IDisposable
{
    private readonly DirectoryInfo workspace = RuntimeProcess.CreateWorkspace("about ");

    public void Dispose() => workspace.Delete(true);

    [Fact]
    public async Task ConsoleOnlyHostRunsWithoutAnHttpRateLimit()
    {
        WriteEnv(("RATE_LIMIT_PER_MINUTE", ""), ("QUEUE_CONNECTION", "sync"));
        var probe = new StartProbe(static _ => { });
        var (exit, output) = await RunAsync(probe, "about");
        Assert.True(exit == 0, output);
        var (worker, log) = await RunAsync(probe, "queue:work", "--once", "--sleep=0");
        Assert.True(worker == 0, log);
    }

    [Theory]
    [InlineData("DB_CONNECTION")]
    [InlineData("AUTH_GUARD")]
    [InlineData("MAINTENANCE_DRIVER")]
    public async Task UnknownDriverNamesStayPrivate(string key)
    {
        WriteEnv((key, "privateValue"));
        var probe = new StartProbe(static _ => { });
        foreach (var command in new string[][] { ["config:show", key], ["about"], ["about", "--json"] })
        {
            var (exit, output) = await RunAsync(probe, command);
            Assert.DoesNotContain("privateValue", output, StringComparison.Ordinal);
            if (command[0] == "config:show")
            {
                Assert.Equal(0, exit);
                Assert.Contains($"{key}=***", output, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task BroadcastSelectionDoesNotConnectDuringAbout()
    {
        WriteEnv(("BROADCAST_CONNECTION", "redis"), ("REDIS_CONNECTION", "127.0.0.1:1,connectTimeout=100,connectRetry=1"));
        var (exit, output) = await RunAsync(new StartProbe(static _ => { }), "about");
        Assert.Equal(0, exit);
        Assert.Contains("redis", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WorkerDoesNotLogAPasswordFragmentFromTheLockStore()
    {
        WriteEnv(("CACHE_STORE", "array"), ("QUEUE_CONNECTION", "sync"), ("DB_PASSWORD", ""),
            ("REDIS_CONNECTION", "localhost,password=abc,CANARY=="));
        using var log = new LogCapture(includeException: true);
        var probe = new StartProbe(services => services.AddLogging(logging => logging.AddProvider(log)));
        var (exit, output) = await RunAsync(probe, "queue:work", "--stop-when-empty", "--sleep=0");
        Assert.Equal(1, exit);
        var messages = output + string.Join(Environment.NewLine, log.Errors);
        Assert.DoesNotContain("CANARY", messages, StringComparison.Ordinal);
        Assert.Contains("REDIS_CONNECTION", messages, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "maintenance: down")]
    [InlineData(false, "maintenance: up")]
    public async Task MaintenanceStateInTheCacheIsReadWithoutAStart(bool isDown, string expected)
    {
        WriteEnv(("MAINTENANCE_DRIVER", "cache"), ("CACHE_STORE", "shared"));
        var probe = new StartProbe(services => services.AddKeyedSingleton<ICacheDriver>("shared", new StateCache(isDown)));

        var (exit, output) = await RunAsync(probe, "about", "--only=environment");

        Assert.Equal(0, exit);
        Assert.Contains(expected, output, StringComparison.Ordinal);
        Assert.Equal((false, false), (probe.IsBooted, probe.IsStarted));
    }

    [Theory]
    [InlineData(false, "could not be read")]
    [InlineData(true, "did not answer in time")]
    public async Task StoreThatCannotTellTheStateGivesUnknownAndAReason(bool isSilent, string reason)
    {
        WriteEnv(("MAINTENANCE_DRIVER", "cache"), ("CACHE_STORE", "shared"));
        var probe = new StartProbe(services =>
        {
            services.AddKeyedSingleton<ICacheDriver>("shared", new BrokenCache(isSilent));
            if (isSilent)
                services.AddSingleton<TimeProvider>(new ShortTime());
        });

        foreach (var (command, state) in new[] { ("--only=environment", "maintenance: unknown"), ("--json", "\"maintenance\":\"unknown\"") })
        {
            var (exit, output, error) = await RunStreamsAsync(probe, "about", command);
            Assert.Equal(0, exit);
            Assert.Contains(state, output, StringComparison.Ordinal);
            Assert.Equal($"The maintenance state is unknown, because the maintenance driver 'cache' {reason}.", error.Trim());
        }

        var (_, _, quiet) = await RunStreamsAsync(probe, "about", "--only=drivers");
        Assert.Empty(quiet);
    }

    [Fact]
    public async Task StoreThatCannotBeCreatedGivesUnknown()
    {
        WriteEnv(("MAINTENANCE_DRIVER", "cache"), ("CACHE_STORE", "shared"));
        var probe = new StartProbe(static services => services.AddKeyedSingleton<ICacheDriver>("shared", static (_, _) => throw new InvalidOperationException("password=hunter2")));

        var (exit, output, error) = await RunStreamsAsync(probe, "about");

        Assert.Equal(0, exit);
        Assert.Contains("maintenance: unknown", output, StringComparison.Ordinal);
        Assert.Equal("The maintenance state is unknown, because the maintenance driver 'cache' could not be read.", error.Trim());
    }

    [Fact]
    public async Task LoginInTheNameOfADriverStaysHidden()
    {
        WriteEnv(("APP_NAME", "https://app.test/?sig=hunter2"), ("CACHE_STORE", "redis://:hunter2@cache.test"), ("MAIL_MAILER", "smtp://user:hunter2@mail.test"));
        var probe = new StartProbe(static services =>
        {
            services.AddSingleton<IMailTransport>(new ArrayMailTransport());
            services.AddKeyedSingleton<ICacheDriver, NullCache>("redis://:hunter2@cache.test");
        });

        foreach (var command in new string[][] { ["about"], ["about", "--json"], ["config:show"] })
        {
            var (exit, output) = await RunAsync(probe, command);
            Assert.Equal(0, exit);
            Assert.DoesNotContain("hunter2", output, StringComparison.Ordinal);
            Assert.Contains("***", output, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("FILESYSTEM_URL", "http://hunter2.test/files/", "FILESYSTEM_URL")]
    [InlineData("RATE_LIMIT_PER_MINUTE", "hunter2", "RATE_LIMIT_PER_MINUTE")]
    public async Task WrongSettingIsNamedWithoutItsValue(string setting, string value, string message)
    {
        WriteEnv((setting, value));
        var probe = new StartProbe(static _ => { });

        foreach (var command in new string[][] { ["about"], ["config:show"], ["migrate"], ["queue:work"] })
        {
            var (exit, _, error) = await RunStreamsAsync(probe, command);
            Assert.NotEqual(0, exit);
            Assert.Contains(message, error, StringComparison.Ordinal);
            Assert.DoesNotContain("hunter2", error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AboutSupportsInstanceDebugSectionFilteringAndDefaultRouting()
    {
        var definition = ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly).WithPackages(Packages.All).WithRouting();
        Assert.Null(definition.MapApiRoutes);
        Assert.Null(definition.RegisterConsoleRoutes);
        Assert.Null(definition.RegisterBroadcastChannels);

        WriteEnv(("APP_INSTANCE", "worker-1"), ("APP_DEBUG", "true"));
        var probe = new StartProbe(static _ => { });
        var (exit, output, _) = await RunStreamsAsync(probe, "about", "--only=environment");
        Assert.Equal(0, exit);
        Assert.Contains("instance: worker-1", output, StringComparison.Ordinal);
        Assert.Contains("debug: enabled", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Drivers", output, StringComparison.Ordinal);

        var (badExit, _, _) = await RunStreamsAsync(probe, "about", "--only=,");
        Assert.Equal(1, badExit);
    }

    private void WriteEnv(params (string Key, string Value)[] settings) =>
        TestEnvFile.Write(workspace.FullName, settings.ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.Ordinal));

    private async Task<(int Exit, string Output)> RunAsync(StartProbe probe, params string[] command)
    {
        var (exit, output, error) = await RunStreamsAsync(probe, command).ConfigureAwait(true);
        return (exit, output + error);
    }

    private async Task<(int Exit, string Output, string Error)> RunStreamsAsync(StartProbe probe, params string[] command)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly).WithPackages(Packages.All).WithProviders(() => [probe])
            .CreateConsole(workspace.FullName)
            .RunAsync(command, output, error, input: null, TestContext.Current.CancellationToken).ConfigureAwait(true);
        return (exit, output.ToString(), error.ToString());
    }

    private sealed class StateCache(bool isDown) : ICacheDriver
    {
        public StoreReach Reach => StoreReach.Process;
        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) =>
            Task.FromResult(isDown && operation.Verb == CacheVerb.Get ? new CacheEntry(MaintenancePayloadCodec.Serialize(new MaintenancePayload()), TimeSpan.Zero) : null);
    }

    private sealed class BrokenCache(bool isSilent) : ICacheDriver
    {
        public StoreReach Reach => StoreReach.Process;
        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) =>
            isSilent ? new TaskCompletionSource<CacheEntry?>().Task : throw new IOException("password=hunter2");
    }

    /// <summary>Every time limit ends at once.</summary>
    private sealed class ShortTime : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, TimeSpan.Zero, period);
    }

    private sealed class StartProbe(Action<IServiceCollection> register) : IServiceProviderModule, IHostedService
    {
        internal bool IsBooted { get; private set; }

        internal bool IsStarted { get; private set; }

        public void Register(IServiceCollection services)
        {
            register(services);
            services.AddHostedService(_ => this);
        }

        public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            IsBooted = true;
            return Task.CompletedTask;
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            IsStarted = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
