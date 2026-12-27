using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class ServicesConfig
{
    internal static void Configure(ApplicationOptionsBuilder config, Env env)
    {
        config.Section("services", new()
        {
            ["sendgrid"] = new ConfigMap
            {
                ["api_key"] = env.OptionalSecret("SENDGRID_API_KEY"),
            },
        });
    }
}
