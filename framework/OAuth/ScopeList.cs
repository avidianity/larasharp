namespace Larasharp.Framework.OAuth;

/// <summary>Reads and writes the space-separated lists that OAuth uses for scopes.</summary>
internal static class ScopeList
{
    internal static string[] Parse(string? value) =>
        [.. (value ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal)];

    internal static string Format(IEnumerable<string> values) => string.Join(' ', values);

    internal static bool IsValidName(string? name) =>
        !string.IsNullOrEmpty(name) && name.All(character => character is '!' or (>= '#' and <= '[') or (>= ']' and <= '~'));
}
