namespace Larasharp.Framework.Configuration;

/// <summary>Creates errors about settings that the console shows to the user. Never put the value of a secret into them.</summary>
public static class SettingsError
{
    private const string Safe = "larasharp.config.safe";

    /// <summary>Creates an error such as <c>REDIS_CONNECTION is required.</c></summary>
    public static InvalidDataException Missing(string setting) => Of(setting, "is required.");

    /// <summary>Creates the error for a setting that nobody changed after copying the example file.</summary>
    public static InvalidDataException Example(string setting) => Of(setting, "still has the value of the example file.");

    /// <summary>Creates an error such as <c>REDIS_DATABASE must be a whole number.</c></summary>
    public static InvalidDataException Of(string setting, string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(setting);
        ArgumentException.ThrowIfNullOrWhiteSpace(problem);
        var error = new InvalidDataException($"{setting} {problem}");
        error.Data[Safe] = true;
        return error;
    }

    /// <summary>Names a missing driver package without echoing a possible connection string.</summary>
    public static InvalidDataException UnregisteredDriver(string setting, string name, string? subject = null)
    {
        const string notRegistered = "names a driver that no installed package registers.";
        if (!DriverName.IsValid(name))
            return Of(subject ?? setting, notRegistered);
        var package = DriverPackages.Find(setting, name);
        var label = subject is null ? $"{setting}={name}" : $"{subject} '{name}'";
        return Of(label, package is null
            ? notRegistered
            : $"needs the package {package.Package}.");
    }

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
        return error.Data[Safe] is true ? error.Message : $"{error.Message} {problem}";
    }
}
