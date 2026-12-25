namespace Larasharp.Framework.Configuration;

/// <summary>Creates errors about settings that the console shows to the user. Never put the value of a secret into them.</summary>
public static class SettingsError
{
    /// <summary>Creates an error such as <c>REDIS_CONNECTION is required.</c></summary>
    public static InvalidDataException Missing(string setting) => Of(setting, "is required.");

    /// <summary>Creates an error such as <c>REDIS_DATABASE must be a whole number.</c></summary>
    public static InvalidDataException Of(string setting, string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(setting);
        ArgumentException.ThrowIfNullOrWhiteSpace(problem);
        var error = new InvalidDataException($"{setting} {problem}");
        error.Data["larasharp.config.safe"] = true;
        return error;
    }
}
