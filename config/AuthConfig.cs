using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class AuthConfig
{
    internal static void Configure(ApplicationOptionsBuilder config)
    {
        config.Auth = config.Auth with
        {
            Default = config.Env("AUTH_GUARD", config.Auth.Default)!,
        };
    }
}
