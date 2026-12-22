using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Larasharp.Tests.Architecture;

public sealed class ProviderTests
{
    [Fact]
    public async Task AllRegistrationsPrecedeBootAndOverridesAreVisible()
    {
        var log = new List<string>();
        var builder = Host.CreateApplicationBuilder();
        var registry = new ProviderRegistry();
        registry.Register(builder.Services, new FirstProvider(log), new LastProvider(log));
        registry.Attach(builder.Services);
        Assert.Equal(["first", "last"], log);
        using var host = builder.Build();
        var token = TestContext.Current.CancellationToken;
        await host.StartAsync(token);
        Assert.Equal(["first", "last", "override", "booted"], log);
        await host.StopAsync(token);
    }

    [Fact]
    public void DuplicateAndLateRegistrationsAreRejected()
    {
        var services = new ServiceCollection();
        var registry = new ProviderRegistry();
        registry.Register(services, new FirstProvider([]));
        Assert.Throws<InvalidOperationException>(() => registry.Register(services, new FirstProvider([])));
        registry.Attach(services);
        Assert.Throws<InvalidOperationException>(() => registry.Register(services, new LastProvider([])));
        Assert.Throws<InvalidOperationException>(() => registry.Attach(services));
    }

    [Fact]
    public async Task FailedBootPreventsLaterProvidersFromStartingAndRollsBackBootedOnes()
    {
        var log = new List<string>();
        var builder = Host.CreateApplicationBuilder();
        var registry = new ProviderRegistry();
        registry.Register(builder.Services, new FirstProvider(log), new BrokenProvider(), new LastProvider(log));
        registry.Attach(builder.Services);
        using var host = builder.Build();
        await Assert.ThrowsAsync<InvalidDataException>(() => host.StartAsync(TestContext.Current.CancellationToken));
        Assert.Equal(["first", "last", "override", "stop:first"], log);
    }

    private sealed class FirstProvider(List<string> log) : IServiceProviderModule
    {
        public void Register(IServiceCollection services)
        {
            log.Add("first");
            services.AddSingleton("default");
        }

        public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            log.Add(services.GetRequiredService<string>());
            return Task.CompletedTask;
        }

        public Task StopAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            log.Add("stop:first");
            return Task.CompletedTask;
        }
    }

    private sealed class LastProvider(List<string> log) : IServiceProviderModule
    {
        public void Register(IServiceCollection services)
        {
            log.Add("last");
            services.AddSingleton("override");
        }

        public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            log.Add("booted");
            return Task.CompletedTask;
        }
    }

    private sealed class BrokenProvider : IServiceProviderModule
    {
        public void Register(IServiceCollection services) => ArgumentNullException.ThrowIfNull(services);

        public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken) =>
            throw new InvalidDataException("Boot failed.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedRegistrationInvalidatesRegistry(bool partial)
    {
        var services = new ServiceCollection();
        var registry = new ProviderRegistry();
        Assert.Throws<InvalidDataException>(() => registry.Register(services, new FailedRegistrationProvider(partial)));
        Assert.Throws<InvalidOperationException>(() => registry.Register(services, new FirstProvider([])));
        Assert.Throws<InvalidOperationException>(() => registry.Attach(services));
    }

    private sealed class FailedRegistrationProvider(bool partial) : IServiceProviderModule
    {
        public void Register(IServiceCollection services)
        {
            if (partial)
                services.AddSingleton(new object());
            throw new InvalidDataException();
        }
    }

    [Fact]
    public async Task ProviderBootCompletesBeforeProviderHostedLifecycleServiceStarts()
    {
        var log = new List<string>();
        var builder = Host.CreateApplicationBuilder();
        var registry = new ProviderRegistry();
        registry.Register(builder.Services, new LifecycleProvider(log));
        registry.Attach(builder.Services);
        using var host = builder.Build();
        var token = TestContext.Current.CancellationToken;
        await host.StartAsync(token);
        Assert.Equal(["boot", "starting"], log);
        await host.StopAsync(token);
    }

    private sealed class LifecycleProvider(List<string> log) : IServiceProviderModule
    {
        public void Register(IServiceCollection services) =>
            services.AddHostedService(_ => new RecordingLifecycleService(log));

        public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            log.Add("boot");
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLifecycleService(List<string> log) : IHostedLifecycleService
    {
        public Task StartingAsync(CancellationToken cancellationToken)
        {
            log.Add("starting");
            return Task.CompletedTask;
        }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
