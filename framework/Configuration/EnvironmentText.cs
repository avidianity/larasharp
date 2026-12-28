using System.Text;

namespace Larasharp.Framework.Configuration;

/// <summary>Reads and changes single entries of an environment file and keeps every other line as it is.</summary>
public static class EnvironmentText
{
    /// <summary>Returns the last value of an entry, or null when it is absent.</summary>
    public static string? Read(string content, string name)
    {
        string? found = null;
        using var reader = new StringReader(content);
        while (reader.ReadLine() is { } line)
        {
            if (TryParseEntry(line, out var entry, out var value) && entry.Equals(name, StringComparison.Ordinal))
                found = value;
        }

        return found;
    }

    /// <summary>Replaces the last entry with this name, which is the one that counts, or appends it.</summary>
    public static string Upsert(string content, string name, string value)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(value);
        var lineEnding = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var trailingNewline = content.EndsWith('\n', StringComparison.Ordinal);
        var lines = content.Split(["\r\n", "\n"], StringSplitOptions.None);
        var limit = trailingNewline && lines.Length > 0 ? lines.Length - 1 : lines.Length;
        var target = Array.FindLastIndex(lines, line =>
            TryParseEntry(line, out var entry, out _) && entry.Equals(name, StringComparison.Ordinal));
        var builder = new StringBuilder(content.Length + value.Length + 32);

        for (var i = 0; i < limit; i++)
        {
            if (i == target)
                builder.Append(name).Append('=').Append(value).Append(lineEnding);
            else
                builder.Append(lines[i]).Append(lineEnding);
        }

        if (target < 0)
            builder.Append(name).Append('=').Append(value).Append(lineEnding);

        return builder.ToString();
    }

    private static bool TryParseEntry(string line, out string name, out string value)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('#', StringComparison.Ordinal))
        {
            name = string.Empty;
            value = string.Empty;
            return false;
        }

        var separator = trimmed.IndexOf('=', StringComparison.Ordinal);
        if (separator <= 0)
        {
            name = string.Empty;
            value = string.Empty;
            return false;
        }

        name = trimmed[..separator].Trim();
        var raw = trimmed[(separator + 1)..].Trim();
        if (raw.Length >= 2 && ((raw[0] == '"' && raw[^1] == '"') || (raw[0] == '\'' && raw[^1] == '\'')))
            raw = raw[1..^1].Trim();
        value = raw;
        return true;
    }
}
