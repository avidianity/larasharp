using Larasharp.Framework.Foundation.Drivers;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Filesystem;

public sealed class FilesystemServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddDriverSetting<IFilesystemDriver>("FILESYSTEM_DISK");
        services.AddSingleton<ServerCheck>(CheckServers);
        services.AddSettings<StorageOptions>(static storage =>
        {
            // Never print a malformed file origin, which may contain credentials.
            if (storage.Origin is not null)
                _ = storage.FileOrigin;
        });
        services.AddTelemetrySource(FilesystemTelemetry.SourceName);
        services.AddTransient(provider => new DriverHealthCheck<IFilesystemDriver>(DefaultDriver(provider)));
        services.AddHealthChecks().AddCheck<DriverHealthCheck<IFilesystemDriver>>("filesystem", timeout: TimeSpan.FromSeconds(5));
        services.AddScoped<FilesystemManager>();
        services.AddSingleton<ILinkScopes, FileLinkScopes>();
        services.AddScoped(provider => provider.GetRequiredService<FilesystemManager>().Disk());
        services.TryAddKeyedSingleton<IFilesystemDriver, MemoryStorage>("array");
        services.TryAddKeyedSingleton<IFilesystemDriver>("local", (provider, _) =>
            new LocalStorage(
                Path.Combine(provider.GetRequiredService<IHostEnvironment>().ContentRootPath, "storage", "app"),
                provider.GetService<StorageOptions>()?.Shared ?? false));
    }

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        DriverLifecycle.InitializeAsync(DefaultDriver(services), cancellationToken);

    private static IFilesystemDriver DefaultDriver(IServiceProvider services) =>
        services.GetRequiredKeyedService<IFilesystemDriver>(services.GetRequiredService<StorageOptions>().Disk);

    private static void CheckServers(IServiceProvider services, ServerIssues issues)
    {
        var storage = services.GetRequiredService<StorageOptions>();
        issues.Check("FILESYSTEM_DISK", services.GetKeyedService<IFilesystemDriver>(storage.Disk));
        if (storage.FileKeyGenerated)
        {
            issues.Add(
                "FILESYSTEM_KEY",
                "FILESYSTEM_KEY was generated randomly for this process, so each server signs temporary file URLs with a different key.",
                "Set FILESYSTEM_KEY to a shared 64-character hexadecimal key across all servers.");
        }
    }
}
