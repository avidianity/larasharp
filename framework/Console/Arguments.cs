namespace Larasharp.Framework.Console;

public sealed class Arguments
{
    private readonly Dictionary<string, List<string>> values = new(StringComparer.Ordinal);

    public string? Get(string name) => values.TryGetValue(name, out var items) ? items[0] : null;

    public IReadOnlyList<string> All(string name) => values.TryGetValue(name, out var items) ? items : [];

    public bool Has(string name) => values.ContainsKey(name);

    internal void Add(string name, string value, bool multiple = false)
    {
        if (!values.TryGetValue(name, out var items))
            values.Add(name, items = []);
        else if (!multiple)
            throw new InvalidDataException($"{CommandRegistry.Message("duplicate")}: --{name}");
        items.Add(value);
    }
}
