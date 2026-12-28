using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Authentication;

/// <summary>The guard used when the application does not name one.</summary>
public sealed record AuthOptions(string? Guard = null) : ISettings<AuthOptions>
{
    public static string Section => "auth";

    public static AuthOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(env.OptionalString("AUTH_GUARD"));
    }

    public void Check(IServiceProvider services)
    {
        if (Guard is null)
            return;
        if (!DriverName.IsValid(Guard))
            throw SettingsError.Invalid("AUTH_GUARD");
        // A settings check can run before the dependencies of scoped guards are available.
        if (services.DriverNames<IAuthGuard>().Contains(Guard, StringComparer.OrdinalIgnoreCase))
            return;
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;
        if (provider.GetService<AuthGuardRegistry>()?.TryResolve(Guard, provider, out _) is true)
            return;
        var names = provider.GetServices<IAuthGuard>().Select(static guard => guard.Name).ToArray();
        if (!names.Contains(Guard, StringComparer.OrdinalIgnoreCase))
            throw SettingsError.UnregisteredDriver("AUTH_GUARD", Guard,
                registered: [.. names.Where(DriverName.IsValid).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)]);
    }
}
