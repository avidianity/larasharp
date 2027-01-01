using System.Globalization;

namespace Larasharp.Framework.Testing.Runner.Cli;

internal readonly record struct ShardSpec(int Index, int Count)
{
    internal static bool TryParse(string? raw, out ShardSpec spec, out string? error)
    {
        spec = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "Shard specification must use '<index>/<count>' (for example, 1/4).";
            return false;
        }

        var slash = raw.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0 || slash == raw.Length - 1 || raw.AsSpan(slash + 1).IndexOf('/') >= 0)
        {
            error = $"Invalid shard '{raw}'. Expected '<index>/<count>' (for example, 1/4).";
            return false;
        }

        if (!int.TryParse(raw.AsSpan(0, slash), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
            || !int.TryParse(raw.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var count))
        {
            error = $"Invalid shard '{raw}'. Shard index and count must be positive integers.";
            return false;
        }

        if (count < 1 || index < 1 || index > count)
        {
            error = $"Invalid shard '{raw}'. Index must be between 1 and count ({count}).";
            return false;
        }

        spec = new ShardSpec(index, count);
        error = null;
        return true;
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Index}/{Count}");
}
