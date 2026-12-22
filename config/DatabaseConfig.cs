using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class DatabaseConfig
{
    internal static void Configure(ApplicationOptionsBuilder config)
    {
        config.Database = config.Database with
        {
            Sticky = config.Database.Sticky,
            RequireHistoryTriggers = config.Database.RequireHistoryTriggers,
        };
    }
}
