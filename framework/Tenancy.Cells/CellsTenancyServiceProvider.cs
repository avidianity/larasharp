using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Commands;
using Larasharp.Framework.Tenancy.Contracts;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: PackageProvider<Larasharp.Framework.Tenancy.CellsTenancyServiceProvider>]

namespace Larasharp.Framework.Tenancy;

/// <summary>
/// Lets the application run as a cell that serves only its own tenants. It registers after <see cref="TenancyServiceProvider"/>, because it replaces some of its services.
/// The setting <c>APP_INSTANCE</c> is the name of the cell. Without a name, the application serves all tenants as before.
/// </summary>
public sealed class CellsTenancyServiceProvider : IServiceProviderModule, ICommandProvider
{
    /// <inheritdoc />
    public IReadOnlyList<CommandEntry> Commands { get; } =
    [
        typeof(CellInstallCommand),
        typeof(CellDescribeCommand),
        typeof(CellMigrateCommand),
        typeof(CellPrepareCommand),
    ];

    /// <inheritdoc />
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSettings<CellSettings>();
        var name = NameOf(services);
        services.AddSingleton(CellsSql.Files);
        services.AddSingleton(CellsSql.TenantFiles);
        services.AddSingleton(provider => CellProcess.Of(
            name, provider.GetService<RunningCommand>(), provider.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IServer))));
        services.AddSingleton(static provider => new CellDirectory(
            provider.GetRequiredService<IDatabaseManager>(), provider.GetRequiredService<ApplicationOptions>().Database));
        services.AddSingleton<CellGate>();
        services.AddSingleton<CellHeart>();
        services.AddSingleton<UnnamedCheck>();
        services.AddSingleton<UnnamedGate>();
        services.AddSingleton<UnnamedWatch>();
        services.AddSingleton<CellStartup>();
        services.AddScoped<CellInstallCommand>();
        services.AddScoped<CellDescribeCommand>();
        services.AddScoped<CellMigrateCommand>();
        services.AddScoped<CellPrepareCommand>();
        if (name.Length > 0)
            RegisterCell(services);
        else
            services.Replace(ServiceDescriptor.Singleton<ITenantGate>(static provider => provider.GetRequiredService<UnnamedGate>()));
    }

    /// <inheritdoc />
    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        return services.GetRequiredService<CellStartup>().StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task StopAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        await services.GetRequiredService<UnnamedWatch>().StopAsync().ConfigureAwait(false);
        await services.GetRequiredService<CellHeart>().StopAsync().ConfigureAwait(false);
    }

    private static void RegisterCell(IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Singleton<ITenantGate>(static provider => provider.GetRequiredService<CellGate>()));
        services.AddSingleton<IMissedTasks, CellMissedTasks>();
        services.Replace(ServiceDescriptor.Scoped<ITokenRevocationStore>(static provider => new DatabaseTokenRevocationStore(
            provider,
            provider.GetRequiredService<IDatabaseManager>(),
            provider.GetRequiredService<ITenancy>(),
            provider.GetRequiredService<TimeProvider>())));
        services.AddSingleton(DatabaseTokenRevocationStore.Place);
    }

    /// <summary>Reads the name of the cell from the settings, which are registered before the providers.</summary>
    private static string NameOf(IServiceCollection services) =>
        (services.LastOrDefault(static service => service.ServiceType == typeof(ApplicationOptions))?.ImplementationInstance as ApplicationOptions)?.App.Instance ?? "";
}
