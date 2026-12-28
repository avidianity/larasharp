namespace Larasharp.Framework.Configuration;

public static class EnvironmentSelection
{
    public static SettingsStore Load(string root, bool allowSample = false)
    {
        var processEnv = SettingsStore.ReadProcessEnvironment();
        var target = processEnv.TryGetValue("APP_ENV", out var envTarget) ? envTarget : null;
        var path = SelectFile(root, target);

        if (!File.Exists(path))
            return LoadWithoutFile(root, path, target, allowSample, processEnv);

        ValidateTargetConflict(path, target);
        return SettingsStore.Load(path, processEnv);
    }

    private static SettingsStore LoadWithoutFile(
        string root,
        string path,
        string? target,
        bool allowSample,
        Dictionary<string, string> processEnv)
    {
        if (processEnv.ContainsKey("APP_NAME"))
            return SettingsStore.FromEnvironment(processEnv, "environment", Path.GetFullPath(root));
        if (allowSample && target is null or "local" && File.Exists(SettingsStore.SamplePath(root)))
            return SettingsStore.LoadLocalDefaults(root, processEnv);
        return SettingsStore.Load(path, processEnv);
    }

    private static void ValidateTargetConflict(string path, string? target)
    {
        if (target is null)
            return;
        FileProtection.Check(path);
        var fileData = SettingsStore.ReadFileRaw(path);
        if (fileData.TryGetValue("APP_ENV", out var fileEnv) && !string.IsNullOrWhiteSpace(fileEnv) && fileEnv != target)
            throw SettingsError.Of("APP_ENV", "conflicts with " + Path.GetFileName(path));
    }

    internal static string SelectFile(string root, string? target)
    {
        if (target is not (null or "local" or "testing" or "staging" or "production"))
            throw new InvalidDataException("APP_ENV");

        var path = Path.Combine(root, ".env");
        if (target is not null && File.Exists(path + "." + target))
            path += "." + target;

        return path;
    }
}
