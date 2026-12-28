namespace Larasharp.Framework.Configuration;

/// <summary>Creates errors about settings that the console shows to the user. Never put the value of a secret into them.</summary>
public static class SettingsError
{
    private static readonly object DriverError = new();
    private const string Safe = "larasharp.config.safe";

    /// <summary>Marks a setting name, without its value, as safe for the console.</summary>
    public static InvalidDataException Invalid(string setting, Exception? cause = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(setting);
        var error = new InvalidDataException(setting, cause);
        error.Data[Safe] = true;
        error.Data["larasharp.config.name"] = true;
        return error;
    }

    /// <summary>Creates an error such as <c>APP_NAME is required.</c></summary>
    public static InvalidDataException Missing(string setting) => Of(setting, "is required.");

    /// <summary>Creates the error for a setting that nobody changed after copying the example file.</summary>
    public static InvalidDataException Example(string setting) => Of(setting, "still has the value of the example file.");

    /// <summary>Creates an error such as <c>DB_PORT must be a whole number.</c></summary>
    public static InvalidDataException Of(string setting, string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(setting);
        ArgumentException.ThrowIfNullOrWhiteSpace(problem);
        var error = new InvalidDataException($"{setting} {problem}");
        error.Data[Safe] = true;
        return error;
    }

    /// <summary>Names the missing package of a known driver. Any other value can be a secret, so the error hides it and lists the registered drivers.</summary>
    /// <param name="setting">The setting that selects the driver.</param>
    /// <param name="name">The selected driver.</param>
    /// <param name="subject">The words that replace the setting in the error, when code selected the driver.</param>
    /// <param name="registered">The names that work in this application.</param>
    public static InvalidDataException UnregisteredDriver(string setting, string name, string? subject = null, params IReadOnlyCollection<string> registered)
    {
        ArgumentNullException.ThrowIfNull(registered);
        const string notRegistered = "names a driver that no installed package registers.";
        var error = DriverPackages.Find(setting, name) is { } package
            ? Of(subject is null ? $"{setting}={name}" : $"{subject} '{name}'", $"needs package {package.Package}.")
            : Of(subject ?? setting, registered.Count == 0 ? notRegistered : $"{notRegistered} Registered: {string.Join(", ", registered)}.");
        error.Data[DriverError] = true;
        return error;
    }

    /// <summary>Names the package of a known driver without exposing an unknown setting value.</summary>
    public static string? DriverPackageName(string setting, string name) => DriverPackages.Find(setting, name)?.Package;

    internal static bool IsDriverError(InvalidDataException error) => error.Data[DriverError] is true;

    /// <summary>Turns an error whose message is safe to show into an error about settings, so the console prints the message.</summary>
    /// <param name="error">The error with the whole sentence. Its message must not contain the value of a setting that can be secret.</param>
    public static InvalidDataException From(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var refusal = new InvalidDataException(error.Message, error);
        refusal.Data[Safe] = true;
        return refusal;
    }

    /// <summary>Gives the whole sentence of an error about a setting. Some errors have only the name of the setting as their message.</summary>
    /// <param name="error">The error about the setting.</param>
    /// <param name="problem">The rest of the sentence when the error has only the name, such as <c>is not valid.</c></param>
    public static string Describe(InvalidDataException error, string problem)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentException.ThrowIfNullOrWhiteSpace(problem);
        return error.Data[Safe] is true && error.Data["larasharp.config.name"] is not true ? error.Message : $"{error.Message} {problem}";
    }
}
