using System.Globalization;
using System.Text;
using Larasharp.Framework.Testing.Runner.Cli;

namespace Larasharp.Framework.Testing.Runner.Timings;

internal static class TimingPathResolver
{
    internal static string ResolveOutputPath(string requestedPath, string projectKey, ShardSpec? shard)
    {
        var projectSlug = SanitizeSlug(Path.GetFileNameWithoutExtension(projectKey));
        var shardSlug = shard is { } spec
            ? string.Create(CultureInfo.InvariantCulture, $"shard-{spec.Index}-of-{spec.Count}")
            : "all";

        var expanded = requestedPath
            .Replace("{project}", projectSlug, StringComparison.OrdinalIgnoreCase)
            .Replace("{shard}", shardSlug, StringComparison.OrdinalIgnoreCase);

        if (IsDirectoryTarget(expanded))
        {
            var fileName = shard is null
                ? $"{projectSlug}.timings.json"
                : $"{projectSlug}.{shardSlug}.timings.json";
            return Path.GetFullPath(Path.Combine(expanded, fileName));
        }

        return Path.GetFullPath(expanded);
    }

    internal static string SanitizeSlug(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "project";

        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_')
                builder.Append(ch);
            else
                builder.Append('_');
        }

        return builder.ToString();
    }

    private static bool IsDirectoryTarget(string path)
    {
        if (Directory.Exists(path))
            return true;

        if (path.Length > 0 && path[^1] is '/' or '\\')
            return true;

        return !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
    }
}
