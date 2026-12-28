namespace Larasharp.Framework.Configuration;

/// <summary>Lists keyed drivers registered in the container so errors and <c>config:show</c> never leak unknown values.</summary>
internal sealed class DriverCatalog(IServiceCollection services)
{
    /// <summary>Lists registered driver names for the service.</summary>
    internal string[] NamesOf(Type serviceType) =>
        [.. RegisteredNames(serviceType).Where(DriverName.IsValid).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private IEnumerable<string> RegisteredNames(Type serviceType)
    {
        var instanceName = services.Where(static entry => !entry.IsKeyedService)
            .Select(static entry => entry.ImplementationInstance).OfType<Setting>()
            .FirstOrDefault(item => item.DriverType == serviceType && item.InstanceName is not null)?.InstanceName;
        foreach (var entry in services)
        {
            if (entry.IsKeyedService)
            {
                if (entry.ServiceType == serviceType && entry.ServiceKey is string key)
                    yield return key;
            }
            else if (entry.ImplementationInstance is Registration registration && registration.DriverType == serviceType)
                yield return registration.Name;
            else if (entry.ServiceType == serviceType && instanceName is not null && entry.ImplementationInstance is { } instance)
                yield return instanceName(instance);
        }
    }

    internal static string Undeclared(string key, string value) =>
        DriverPackages.IsDriverSetting(key) ? ConfigMasking.Hidden : value;

    /// <summary>Hides unknown driver names and credentials for display.</summary>
    internal string MaskDisplay(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var driverSetting = services
            .Where(static descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(Setting))
            .Select(static descriptor => descriptor.ImplementationInstance as Setting)
            .FirstOrDefault(setting => setting is not null && setting.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (driverSetting is null)
            return Undeclared(key, value);
        var names = NamesOf(driverSetting.DriverType);
        var known = driverSetting.List
            ? value.Split(',', StringSplitOptions.TrimEntries).All(IsKnown)
            : IsKnown(value);
        return known ? ConfigMasking.MaskCredentials(value) : ConfigMasking.Hidden;

        bool IsKnown(string candidate) => candidate == driverSetting.Fallback || names.Contains(candidate, StringComparer.Ordinal);
    }

    internal sealed record Registration(Type DriverType, string Name);
    internal sealed record Setting(string Name, Type DriverType, Func<object, string>? InstanceName, bool List, string? Fallback);
}
