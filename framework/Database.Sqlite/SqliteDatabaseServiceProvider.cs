using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

[assembly: PackageProvider<Larasharp.Framework.Database.SqliteDatabaseServiceProvider>]

namespace Larasharp.Framework.Database;

/// <summary>Registers the SQLite database driver under the <c>sqlite</c> connection name.</summary>
public sealed class SqliteDatabaseServiceProvider : IServiceProviderModule, IFailureDescriber
{
    /// <summary>Keeps a driver that the application registered under the same name before.</summary>
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IFailureDescriber>(this));
        services.TryAddKeyedSingleton<IDatabaseDriver, SqliteDatabaseDriver>(SqliteConnectionOptions.DriverName);
        services.AddSettingsWhen<SqliteSettings>(IsSelected);
    }

    private static bool IsSelected(IServiceProvider provider) =>
        provider.FindSettings<DatabaseOptions>()?.ResolveDriverName(provider) == SqliteConnectionOptions.DriverName;

    string? IFailureDescriber.Describe(Exception error) =>
        error is Microsoft.Data.Sqlite.SqliteException refusal ? SqliteDatabaseDriver.DescribeRefusal(refusal.SqliteErrorCode) : null;
}
