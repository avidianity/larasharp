using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Database;

/// <summary>Registers the SQLite database driver under the <c>sqlite</c> connection name.</summary>
public sealed class SqliteDatabaseServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddDatabaseDriver<SqliteDatabaseDriver>("sqlite");
    }
}
