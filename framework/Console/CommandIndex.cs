namespace Larasharp.Framework.Console;

internal sealed class CommandIndex<T>
{
    private readonly SortedDictionary<string, T> primary = new(StringComparer.Ordinal);
    private readonly Dictionary<string, T> aliases = new(StringComparer.Ordinal);

    internal IEnumerable<T> PrimaryValues => primary.Values;

    internal void Add(Command definition, T entry, string paramName)
    {
        if (primary.ContainsKey(definition.Name) || aliases.ContainsKey(definition.Name))
            throw new ArgumentException($"Duplicate command: {definition.Name}", paramName);
        foreach (var alias in definition.Aliases)
        {
            if (string.Equals(alias, definition.Name, StringComparison.Ordinal)
                || primary.ContainsKey(alias)
                || aliases.ContainsKey(alias))
            {
                throw new ArgumentException($"Duplicate command alias: {alias}", paramName);
            }
        }
        primary.Add(definition.Name, entry);
        foreach (var alias in definition.Aliases)
            aliases.Add(alias, entry);
    }

    internal bool TryGet(string name, out T entry) =>
        primary.TryGetValue(name, out entry!) || aliases.TryGetValue(name, out entry!);
}
