namespace Larasharp.Framework.Configuration;

public static class EnvironmentSelection
{
    public static ApplicationOptions Load(string root, bool allowSample = false)
    {
        var target = Environment.GetEnvironmentVariable("APP_ENV");
        var path = SelectFile(root, target);
        if (allowSample && target is null or "local" && !File.Exists(path))
            return ApplicationOptions.LoadLocalDefaults(root);

        var settings = ApplicationOptions.Load(path);
        if (target is not null && target != settings.App.Environment)
            throw new InvalidDataException("APP_ENV conflicts with " + Path.GetFileName(path));
        return settings;
    }

    private static string SelectFile(string root, string? target)
    {
        if (target is not (null or "local" or "testing" or "staging" or "production"))
            throw new InvalidDataException("APP_ENV");

        var path = Path.Combine(root, ".env");
        if (target is not null && File.Exists(path + "." + target))
            path += "." + target;

        return path;
    }
}
