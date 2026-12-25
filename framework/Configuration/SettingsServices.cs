namespace Larasharp.Framework.Configuration;

/// <summary>Gives service providers access to the settings of their package.</summary>
public static class SettingsServices
{
    /// <summary>Fails when no package registered the driver that a setting selects.</summary>
    public static void CheckDriver<TDriver>(this IServiceProvider services, string setting, string name)
        where TDriver : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(setting);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (services.GetRequiredService<IServiceProviderIsKeyedService>().IsKeyedService(typeof(TDriver), name))
            return;
        var package = DriverPackages.Find(setting, name);
        throw SettingsError.Of($"{setting}={name}", package is null
            ? "names a driver that no installed package registers."
            : $"needs the package {package.Package}.");
    }
}
