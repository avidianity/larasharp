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
            .Where(DriverName.IsValid)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    public bool IsRegistered(Type serviceType, string name) =>
        services.Any(descriptor => descriptor.IsKeyedService
            && descriptor.ServiceType == serviceType
            && descriptor.ServiceKey is string key
            && string.Equals(key, name, StringComparison.Ordinal));

    public string MaskDisplay(string key, string value)
    {
        var driverSetting = services
            .Where(static descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(Setting))
            .Select(static descriptor => descriptor.ImplementationInstance as Setting)
            .FirstOrDefault(setting => setting is not null && setting.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (driverSetting is null)
            return value;
        return DriverPackages.Find(driverSetting.Name, value) is not null || IsRegistered(driverSetting.DriverType, value)
            || (driverSetting.InstanceName is { } name && services.Any(entry => !entry.IsKeyedService
                && entry.ServiceType == driverSetting.DriverType && entry.ImplementationInstance is { } instance && name(instance) == value))
            ? value
            : ConfigMasking.Hidden;
    }

    internal sealed record Setting(string Name, Type DriverType, Func<object, string>? InstanceName);
}
