using System.Collections.Frozen;
using dotenv.net;

namespace Larasharp.Framework.Configuration;

public sealed partial class SettingsStore
{
    internal string FileName { get; private init; } = "environment";
    private SettingsStore? LocalDefaults { get; init; }

    /// <summary>Checks original sample values before process overrides can hide unsafe defaults.</summary>
    public void CheckLocalDefaults(Action<SettingsStore> check)
    {
        ArgumentNullException.ThrowIfNull(check);
        if (LocalDefaults is not null)
            check(LocalDefaults);
    }

    internal IReadOnlyDictionary<string, string> Raw => raw;

    /// <summary>Applies changes to a separate copy before provider registration.</summary>
    public SettingsStore Configure(Action<SettingsStore>? configure)
    {
        if (configure is null)
            return this;
        var copy = Copy();
        configure(copy);
        return copy;
    }

    public static SettingsStore Load(string path) => Load(path, overrides: null);

    public static SettingsStore Load(string path, IReadOnlyDictionary<string, string>? overrides)
    {
        FileProtection.Check(path);
        return Read(path, overrides);
    }

    public static SettingsStore FromEnvironment(IReadOnlyDictionary<string, string>? variables = null, string sourceName = "environment") =>
        FromEnvironment(variables, sourceName, basePath: null);

    internal static SettingsStore FromEnvironment(
        IReadOnlyDictionary<string, string>? variables,
        string sourceName,
        string? basePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        var data = variables is null
            ? ReadProcessEnvironment()
            : CopyOverrides(variables);
        return new(data.ToFrozenDictionary(StringComparer.Ordinal), basePath) { FileName = sourceName };
    }

    public static SettingsStore LoadLocalDefaults(string root)
    {
        var raw = ReadFileRaw(SamplePath(root));
        var basePath = Path.GetDirectoryName(Path.GetFullPath(SamplePath(root)));
        var sample = new SettingsStore(new Dictionary<string, string>(raw, StringComparer.Ordinal), basePath);
        var options = Read(SamplePath(root), overrides: null, sample);
        if (options.Get<AppOptions>().Environment != "local")
            throw new InvalidDataException("APP_ENV");
        return options;
    }

    /// <summary>Only the sample itself must be harmless. The values of the process environment are real.</summary>
    internal static SettingsStore LoadLocalDefaults(string root, IReadOnlyDictionary<string, string> overrides)
    {
        var sample = LoadLocalDefaults(root);
        return Read(SamplePath(root), overrides, sample.LocalDefaults);
    }

    internal static string SamplePath(string root) => Path.Combine(root, ".env.example");

    internal static Dictionary<string, string> ReadProcessEnvironment()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is not string key || entry.Value is not string raw)
                continue;
            var trimmed = raw.Trim();
            if (trimmed.Length > 0)
                result[key] = trimmed;
        }
        return result;
    }

    internal static IDictionary<string, string> ReadFileRaw(string path)
    {
        try
        {
            return DotEnv.Read(new DotEnvOptions(ignoreExceptions: false, envFilePaths: [path],
                trimValues: true, overwriteExistingVars: true, supportVariableExpansion: false));
        }
        catch (FileNotFoundException error) when (error.FileName is null)
        {
            throw new FileNotFoundException(error.Message, path, error);
        }
    }

    private static SettingsStore Read(string path, IReadOnlyDictionary<string, string>? overrides, SettingsStore? sampleSettings = null)
    {
        var data = new Dictionary<string, string>(ReadFileRaw(path), StringComparer.Ordinal);
        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                var trimmed = value?.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                    data[key] = trimmed;
            }
        }
        return new(data.ToFrozenDictionary(StringComparer.Ordinal), Path.GetDirectoryName(Path.GetFullPath(path)))
        {
            FileName = Path.GetFileName(path),
            LocalDefaults = sampleSettings,
        };
    }

    private static Dictionary<string, string> CopyOverrides(IReadOnlyDictionary<string, string> variables)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in variables)
        {
            var trimmed = value?.Trim();
            if (!string.IsNullOrEmpty(trimmed))
                result[key] = trimmed;
        }
        return result;
    }
}
