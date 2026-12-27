using Larasharp.Framework.Authentication;
using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class AuthConfig
{
    internal static void Configure(SettingsStore settings)
    {
        settings.Change<AuthOptions>((auth, env) => auth with { Guard = env.OptionalString("AUTH_GUARD", auth.Guard) });
        settings.Change<JwtOptions>((jwt, env) => jwt with
        {
            Issuer = env.OptionalString("JWT_ISSUER", jwt.Issuer),
            Audience = env.OptionalString("JWT_AUDIENCE", jwt.Audience),
            CookieName = env.OptionalString("JWT_COOKIE_NAME", jwt.CookieName),
        });
    }
}
