using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Logging.Drivers;
using Larasharp.Framework.Support;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: Larasharp.Framework.Foundation.PackageProvider<Larasharp.Framework.Telemetry.TelemetryServiceProvider>]

namespace Larasharp.Framework.Telemetry;

public sealed class TelemetryServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.HasSettings() && !services.Any(static entry => entry.ServiceType == typeof(TelemetryOptions)))
            return;
        services.AddSettings<TelemetryOptions>();
        services.TryAddSingleton(provider => new TelemetryStatus(provider.GetRequiredService<TelemetryOptions>().Enabled));
        services.TryAddSingleton(provider =>
        {
            var app = provider.RequireSettings<AppOptions>();
            var options = provider.GetRequiredService<TelemetryOptions>();
            var settings = provider.GetService<TelemetrySettings>();
            return new TelemetryProvider(
                options,
                app.Name,
                app.Environment,
                settings?.ServiceVersion ?? typeof(TelemetryServiceProvider).Assembly.GetName().Version?.ToString(3),
                settings,
                provider.GetServices<TelemetrySource>());
        });
        services.TryAddKeyedSingleton<ILogDriver>("otel", (provider, _) =>
            new OpenTelemetryLogDriver(provider.GetRequiredService<TelemetryProvider>().Logger));
        services.TryAddKeyedSingleton<ILogDriver>("opentelemetry", (provider, _) =>
            new OpenTelemetryLogDriver(provider.GetRequiredService<TelemetryProvider>().Logger));
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        cancellationToken.ThrowIfCancellationRequested();
        _ = services.GetService<TelemetryProvider>();
        return Task.CompletedTask;
    }

    public async Task StopAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.GetService<TelemetryProvider>() is not { } telemetry || cancellationToken.IsCancellationRequested)
            return;
        await Task.Run(() => { _ = telemetry.TryForceFlush(); }, CancellationToken.None)
            .WaitAsync(cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
