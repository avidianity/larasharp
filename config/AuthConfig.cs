using Larasharp.Framework.Authentication;
using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class AuthConfig
{
    internal static void Configure(SettingsStore settings) =>
        settings.Change<AuthOptions>((auth, env) => auth with { Guard = env.OptionalString("AUTH_GUARD", auth.Guard) });
}
