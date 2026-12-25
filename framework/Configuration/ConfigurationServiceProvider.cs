using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Configuration;

public sealed class ConfigurationServiceProvider(ApplicationOptions options) : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        var repository = new ConfigRepository(options);
        options.Settings.Freeze();
        services.AddSingleton(options);
        services.AddSingleton(options.Settings);
        services.AddSingleton(repository);
        services.AddSingleton<IConfigRepository>(repository);
        services.AddSingleton(options.App);
        services.AddSingleton(options.Database);
        services.AddSingleton(options.Queue);
        services.AddSingleton(options.Cache);
        services.AddSingleton(options.Storage);
        services.AddSingleton(options.Log);
        services.AddSingleton(options.RateLimits);
        services.AddSingleton(options.Telemetry);
        if (string.Equals(options.App.MaintenanceDriver, "file", StringComparison.Ordinal))
        {
            services.TryAddSingleton<IMaintenanceMode>(provider =>
                new FileMaintenanceMode(provider.GetService<IHostEnvironment>()?.ContentRootPath ?? AppContext.BaseDirectory));
        }
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        foreach (var check in services.GetServices<SettingsCheck>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            check.Run(services);
        }
        return Task.CompletedTask;
    }
}
