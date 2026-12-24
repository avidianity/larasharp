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
