using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Telemetry;

public sealed class TelemetryServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services) =>
        services.AddSingleton(provider => new TelemetryProvider(provider.GetRequiredService<ApplicationOptions>().Telemetry));

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = services.GetRequiredService<TelemetryProvider>();
        return Task.CompletedTask;
    }
}
