namespace Larasharp.Framework.Configuration;

/// <summary>Lists keyed drivers registered in the container so errors and <c>config:show</c> never leak unknown values.</summary>
internal sealed class DriverCatalog(IServiceCollection services)
{
    public string[] NamesOf(Type serviceType) =>
        [.. services
            .Where(descriptor => descriptor.IsKeyedService
                && descriptor.ServiceType == serviceType
                && descriptor.ServiceKey is string)
            .Select(static descriptor => (string)descriptor.ServiceKey!)
            .Concat(services.Where(static entry => !entry.IsKeyedService)
                .Select(static entry => entry.ImplementationInstance).OfType<Registration>()
                .Where(entry => entry.DriverType == serviceType).Select(static entry => entry.Name))
            .Where(DriverName.IsValid)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    public bool IsRegistered(Type serviceType, string name) =>
        services.Any(descriptor => descriptor.IsKeyedService
            && descriptor.ServiceType == serviceType
            && descriptor.ServiceKey is string key
            && string.Equals(key, name, StringComparison.Ordinal));

    internal static string Undeclared(string key, string value) =>
        DriverPackages.IsDriverSetting(key) ? ConfigMasking.Hidden : value;

    public string MaskDisplay(string key, string value)
    {
        var driverSetting = services
            .Where(static descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(Setting))
            .Select(static descriptor => descriptor.ImplementationInstance as Setting)
            .FirstOrDefault(setting => setting is not null && setting.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (driverSetting is null)
            return Undeclared(key, value);
        var known = driverSetting.List
            ? value.Split(',', StringSplitOptions.TrimEntries).All(IsKnown)
            : IsKnown(value);
        return known ? ConfigMasking.MaskUrl(value) : ConfigMasking.Hidden;

        bool IsKnown(string candidate) => candidate == driverSetting.Fallback
            || IsRegistered(driverSetting.DriverType, candidate)
            || services.Any(entry => !entry.IsKeyedService && entry.ImplementationInstance is Registration registration
                && registration.DriverType == driverSetting.DriverType && registration.Name == candidate)
            || (driverSetting.InstanceName is { } name && services.Any(entry => !entry.IsKeyedService
                && entry.ServiceType == driverSetting.DriverType && entry.ImplementationInstance is { } instance && name(instance) == candidate));
    }

    internal sealed record Registration(Type DriverType, string Name);
    internal sealed record Setting(string Name, Type DriverType, Func<object, string>? InstanceName, bool List, string? Fallback);
}
