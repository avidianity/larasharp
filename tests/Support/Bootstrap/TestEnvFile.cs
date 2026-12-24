using Larasharp.Framework.Bootstrap;

namespace Larasharp.Tests.Support.Bootstrap;

public static class TestEnvFile
{
    public static void Write(string root, IReadOnlyDictionary<string, string> overrides)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(overrides);
        var envPath = Path.Combine(root, ".env");
        if (!File.Exists(envPath))
            EnvironmentFile.Initialize(root);

        var lines = File.ReadAllLines(envPath).ToList();
        foreach (var (key, value) in overrides)
        {
            var prefix = key + "=";
            var index = lines.FindIndex(line => line.StartsWith(prefix, StringComparison.Ordinal));
            if (index >= 0)
                lines[index] = prefix + value;
            else
                lines.Add(prefix + value);
        }
        File.WriteAllLines(envPath, lines);
    }
}
