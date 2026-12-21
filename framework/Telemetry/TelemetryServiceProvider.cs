using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Telemetry;

public sealed class TelemetryServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services) =>
        services.AddSingleton(provider =>
        {
            var options = provider.GetRequiredService<ApplicationOptions>();
            return new TelemetryProvider(
                options.Telemetry,
                options.App.Name,
                options.App.Environment,
                typeof(TelemetryServiceProvider).Assembly.GetName().Version?.ToString(3));
        });

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = services.GetRequiredService<TelemetryProvider>();
        return Task.CompletedTask;
    }
}
