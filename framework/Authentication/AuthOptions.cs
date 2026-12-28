using Larasharp.Framework.Authentication.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Authentication;

/// <summary>The guard used when the application does not name one.</summary>
public sealed record AuthOptions(string? Guard = null) : ISettingsResolver<AuthOptions>
{
    public static string Section => "auth";

    AuthOptions ISettingsResolver<AuthOptions>.Resolve(IServiceProvider services) =>
        Guard is null && services.GetService<DefaultAuthGuard>()?.Name is { } name ? new AuthOptions(name) : this;

    public static AuthOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(env.OptionalString("AUTH_GUARD"));
    }

    public void Check(IServiceProvider services)
    {
        if (Guard is null)
            return;
        var names = services.DriverNames<IAuthGuard>()
            .Concat(services.GetService<AuthGuardRegistry>()?.Names ?? [])
            .Where(DriverName.IsValid).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
        if (!names.Contains(Guard, StringComparer.OrdinalIgnoreCase))
            throw SettingsError.UnregisteredDriver("AUTH_GUARD", Guard, registered: names);
    }
}
