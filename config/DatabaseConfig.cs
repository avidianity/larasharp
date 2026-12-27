using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;

namespace Larasharp.App.Config;

internal static class DatabaseConfig
{
    internal static void Configure(SettingsStore settings) =>
        settings.Change<DatabaseOptions>((database, env) => database with
        {
            Driver = env.String("DB_CONNECTION", "pgsql"),
            RequireHistoryTriggers = env.Bool("DB_REQUIRE_HISTORY_TRIGGERS", database.RequireHistoryTriggers),
        });
}
