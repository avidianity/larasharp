using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Testing.Runner.Tia;

internal static class TiaEnvironmentFingerprint
{
    private static readonly string[] TrackedExactKeys =
    [
        "APP_ENV",
        "ASPNETCORE_ENVIRONMENT",
        "CACHE_STORE",
        "DB_CONNECTION",
        "DOTNET_ENVIRONMENT",
        "QUEUE_CONNECTION",
    ];

    private static readonly string[] TrackedPrefixes =
    [
        "LARASHARP_",
        "TESTING_",
    ];

    internal static string Compute(
        string configuration,
        IReadOnlyDictionary<string, string?>? environment = null)
    {
        var env = environment ?? ReadCurrentEnvironment();
        var builder = new StringBuilder();
        builder.Append("framework=").AppendLine(RuntimeInformation.FrameworkDescription);
        builder.Append("os=").AppendLine(RuntimeInformation.OSDescription);
        builder.Append("arch=").AppendLine(RuntimeInformation.OSArchitecture.ToString());
        builder.Append("config=").AppendLine(configuration);

        var relevantKeys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var key in env.Keys)
        {
            if (IsTrackedKey(key))
                relevantKeys.Add(key);
        }

        foreach (var key in relevantKeys)
            builder.Append("env:").Append(key).Append('=').AppendLine(env[key] ?? string.Empty);

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(bytes);
    }

    private static bool IsTrackedKey(string key)
    {
        if (Array.IndexOf(TrackedExactKeys, key) >= 0)
            return true;

        foreach (var prefix in TrackedPrefixes)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static Dictionary<string, string?> ReadCurrentEnvironment()
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key)
                result[key] = entry.Value as string;
        }

        return result;
    }
}
