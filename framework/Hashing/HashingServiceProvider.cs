using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Hashing.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Hashing;

/// <summary>Registers the hash manager. Each driver package registers its own drivers.</summary>
public sealed class HashingServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSettings<HashingOptions>(static _ => { });
        services.AddDriverSetting<IHasher>("HASH_DRIVER");
        services.AddTelemetrySource(HashingTelemetry.SourceName);

        services.TryAddSingleton<IHashManager>(static provider =>
        {
            var options = provider.GetService<HashingOptions>() ?? new HashingOptions();
            var driver = options.ResolveDriver(provider);
            provider.CheckDriver<IHasher>("HASH_DRIVER", driver ?? "");
            return new HashManager(driver!, provider);
        });
        services.TryAddSingleton<IHasher>(static provider => provider.GetRequiredService<IHashManager>());
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        cancellationToken.ThrowIfCancellationRequested();
        if ((services.GetService<HashingOptions>() ?? new HashingOptions()).ResolveDriver(services) is not null)
            _ = services.GetRequiredService<IHashManager>().Driver();
        return Task.CompletedTask;
    }
}
