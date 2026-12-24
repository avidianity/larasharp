namespace Larasharp.Framework.Mcp.Server;

/// <summary>The primitives of one kind, in a fixed order so that lists and cursors stay stable across servers.</summary>
internal sealed class McpEntries<TAttribute>(Func<TAttribute, string> key)
    where TAttribute : McpPrimitiveAttribute
{
    private readonly SortedList<string, McpEntry<TAttribute>> entries = new(StringComparer.Ordinal);

    public int Count => entries.Count;

    public IList<McpEntry<TAttribute>> All => entries.Values;

    public McpEntry<TAttribute>? Find(string name) => entries.GetValueOrDefault(name);

    public void Add(Type type, TAttribute attribute)
    {
        McpNames.Check(attribute.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(attribute.Description);
        var name = key(attribute);
        if (!entries.TryAdd(name, new McpEntry<TAttribute>(name, type, attribute)))
            throw new InvalidOperationException($"{type.Name} and {entries[name].Type.Name} both declare '{name}'.");
    }
}
