using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;

namespace Larasharp.Tests.Support.Database;

/// <summary>A driver that the framework does not know. It has a setting of its own, and keeps its data in a SQLite file.</summary>
internal sealed class AcmeDatabaseDriver() : DelegatingDatabaseDriver(new SqliteDatabaseDriver(), DriverName)
{
    internal const string DriverName = "acme";

    public override DatabaseConnectionOptions ReadSettings(Env env, string connection, string basePath)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new SqliteConnectionOptions(connection, env.OptionalString("ACME_FILE") ?? throw SettingsError.Missing("ACME_FILE"))
        {
            BasePath = basePath,
            Driver = DriverName,
        };
    }
}
