namespace Larasharp.Platform.Console;

internal sealed class Arguments
{
    private readonly Dictionary<string, List<string>> values = new(StringComparer.Ordinal);

    internal string? Get(string name) => values.TryGetValue(name, out var items) ? items[0] : null;

    internal IReadOnlyList<string> All(string name) => values.TryGetValue(name, out var items) ? items : [];

    internal bool Has(string name) => values.ContainsKey(name);

    internal void Add(string name, string value, bool multiple = false)
    {
        if (!values.TryGetValue(name, out var items))
            values.Add(name, items = []);
        else if (!multiple)
            throw new InvalidDataException($"{CommandLine.Message("duplicate")}: --{name}");
        items.Add(value);
    }
}
