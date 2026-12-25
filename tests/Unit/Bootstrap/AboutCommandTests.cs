using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Tests.Support.Bootstrap;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Larasharp.Tests.Unit.Bootstrap;

/// <summary>The command describes the application. It must not start it, and it must not show a secret.</summary>
public sealed class AboutCommandTests : IDisposable
{
    private readonly DirectoryInfo workspace = RuntimeProcess.CreateWorkspace("about ");

    public void Dispose() => workspace.Delete(true);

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

    [Fact]
    public async Task LoginInTheNameOfADriverStaysHidden()
    {
        WriteEnv(("CACHE_STORE", "redis://:hunter2@cache.test"), ("MAIL_MAILER", "smtp://user:hunter2@mail.test"));
        var probe = new StartProbe(static services => services.AddSingleton<IMailTransport>(new ArrayMailTransport()));

        foreach (var command in new string[][] { ["about"], ["about", "--json"], ["config:show"] })
        {
            var (exit, output) = await RunAsync(probe, command);
            Assert.Equal(0, exit);
            Assert.DoesNotContain("hunter2", output, StringComparison.Ordinal);
            Assert.Contains("***", output, StringComparison.Ordinal);
        }
    }

    private void WriteEnv(params (string Key, string Value)[] settings) =>
        TestEnvFile.Write(workspace.FullName, settings.ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.Ordinal));

    private async Task<(int Exit, string Output)> RunAsync(StartProbe probe, params string[] command)
    {
        using var output = new StringWriter();
        var exit = await ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly).WithProviders(() => [probe])
            .CreateConsole(workspace.FullName)
            .RunAsync(command, output, output, input: null, TestContext.Current.CancellationToken).ConfigureAwait(true);
        return (exit, output.ToString());
    }

    private sealed class StateCache(bool isDown) : ICacheDriver
    {
        public Task<string?> ExecuteAsync(CacheOperation operation) =>
            Task.FromResult(isDown && operation.Verb == "get" ? MaintenancePayloadCodec.Serialize(new MaintenancePayload()) : null);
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
