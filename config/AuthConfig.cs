using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class AuthConfig
{
    internal static void Configure(ApplicationOptionsBuilder config, Env env)
    {
        config.Auth = new AuthOptions(
            Default: env.String("AUTH_GUARD", config.Auth.Default));

        config.Section("auth", new()
        {
            ["defaults"] = new ConfigMap
            {
                ["guard"] = config.Auth.Default,
            },
            ["guards"] = new ConfigMap
            {
                ["jwt"] = new ConfigMap
                {
                    ["algorithm"] = env.String("JWT_ALGORITHM", "HS256"),
                    ["issuer"] = env.OptionalString("JWT_ISSUER"),
                    ["audience"] = env.OptionalString("JWT_AUDIENCE"),
                    ["ttl_minutes"] = env.Int("JWT_TTL_MINUTES", 60),
                    ["refresh_ttl_minutes"] = env.Int("JWT_REFRESH_TTL_MINUTES", 20160),
                    ["leeway_seconds"] = env.Int("JWT_LEEWAY_SECONDS", 0),
                    ["cookie_name"] = env.OptionalString("JWT_COOKIE_NAME"),
                },
            },
        });
    }
}
