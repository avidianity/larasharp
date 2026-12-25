using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Router;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text;

namespace Larasharp.Framework.Tenancy;

/// <summary>
/// Registers the router that sends each request to the cell of its tenant. Register it in a project of its own, and call <c>app.MapCellRouter()</c>.
/// The settings come from the environment, or from the file <c>.env</c> in the current folder.
/// </summary>
public sealed class CellsRouterTenancyServiceProvider : IServiceProviderModule
{
    /// <inheritdoc />
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Register(services, RouterSettings.Read(Directory.GetCurrentDirectory()));
    }

    internal static void Register(IServiceCollection services, RouterSettings settings)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpForwarder();
        // These write every address to the log, and an address can contain the signature of a file link or the key of a tenant.
        services.AddLogging(static logging => logging
            .AddFilter("Yarp.ReverseProxy", LogLevel.Warning)
            .AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning));
        services.AddSingleton(settings);
        services.AddSingleton<IDatabaseManager>(static provider => new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { [CellsSql.Driver] = new PostgresDatabaseDriver() },
            DatabaseConnectionOptions.FromOptions(provider.GetRequiredService<RouterSettings>().Central)));
        services.AddSingleton(new CellProcess(string.Empty, CellProcess.Router));
        services.AddSingleton(static provider => new CellDirectory(
            provider.GetRequiredService<IDatabaseManager>(), provider.GetRequiredService<RouterSettings>().Central));
        services.AddSingleton<RouteTable>();
        services.AddSingleton<RouterHeart>();
        services.AddHostedService(static provider => provider.GetRequiredService<RouterHeart>());
        services.AddSingleton<RouteChoice>();
        services.AddSingleton<CellClient>();
        services.AddSingleton<CellTransformer>();
        services.AddSingleton<RequestRouter>();
        services.Configure<HostOptions>(options => options.ShutdownTimeout = settings.StopDelay + settings.StopLimit);
        services.Configure<KestrelServerOptions>(static options =>
        {
            // The cell limits the size and the speed of a body, and its answers pass with the bytes and the server name that it chose.
            options.Limits.MaxRequestBodySize = null;
            options.Limits.MinRequestBodyDataRate = null;
            options.AddServerHeader = false;
            options.ResponseHeaderEncodingSelector = static _ => Encoding.Latin1;
        });
    }
}
