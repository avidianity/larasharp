namespace Larasharp.Framework.Broadcasting;

/// <summary>Names the package of a known driver for the error of a missing driver. No other code reads these names.</summary>
internal static class BroadcastDriverPackages
{
    private static readonly Dictionary<string, string> Packages = new(StringComparer.Ordinal)
    {
        ["pusher"] = "Larasharp.Broadcasting.Pusher",
        ["reverb"] = "Larasharp.Broadcasting.Pusher",
        ["redis"] = "Larasharp.Broadcasting.Redis",
    };

    internal static InvalidOperationException Missing(string driver, bool isDefault) => new(
        Packages.TryGetValue(driver, out var package)
            ? $"{(isDefault ? $"BROADCAST_CONNECTION={driver}" : $"Broadcast connection '{driver}'")} needs the package {package}."
            : $"Broadcast driver '{driver}' is not registered.");
}
