namespace Larasharp.Framework.Configuration;

public sealed record AppOptions(string Name, string Environment)
{
    public bool Debug { get; init; }
    public bool MultiServer { get; init; }
    public string MaintenanceDriver { get; init; } = "file";
    public Uri? Url { get; init; }
    public string Timezone { get; init; } = "UTC";
    public string Locale { get; init; } = "en";
    public string FallbackLocale { get; init; } = "en";

    /// <summary>
    /// Gets the name of this installation among several that share a database or Redis, or an empty string for a single one.
    /// It comes from <c>APP_INSTANCE</c> only, so code that replaces these options cannot lose it.
    /// </summary>
    public string Instance { get; internal init; } = "";

    /// <summary>Gets the start of the keys that belong to this installation alone.</summary>
    internal string KeyScope => Instance.Length == 0 ? $"{Name}:{Environment}" : $"{Name}:{Environment}@{Instance}";

    public bool IsLocal => Environment == "local";
    public bool IsTesting => Environment == "testing";
    public bool IsStaging => Environment == "staging";
    public bool IsProduction => Environment == "production";

    public bool IsEnvironment(params string[] environments)
    {
        ArgumentNullException.ThrowIfNull(environments);
        return environments.Any(env => string.Equals(Environment, env, StringComparison.OrdinalIgnoreCase));
    }
}
