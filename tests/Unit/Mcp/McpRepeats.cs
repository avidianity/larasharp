using System.Text.Json;
using System.Text.Json.Serialization;

namespace Larasharp.Tests.Unit.Mcp;

/// <summary>Records that use one type several times, which the schema exporter writes as references.</summary>
internal static class McpRepeats
{
    internal sealed record Address(string City, int Floor);

    internal sealed record TwoLists(List<Address> Added, List<Address> Removed);

    internal sealed record ThreeUses(List<Address> Added, List<Address> Removed, IReadOnlyList<Address>? Kept);

    internal sealed record Maps(Dictionary<string, Address> Homes, Dictionary<string, Address> Offices, Dictionary<string, Dictionary<string, Address>> Regions);

    /// <summary>The second use refers to parts of the first one, which contain references themselves.</summary>
    internal sealed record Nested([property: JsonPropertyName("a/b~c% é")] TwoLists First, TwoLists Second);

    internal sealed record Folder(string Name, List<Folder> Folders);

    internal sealed record Author(string Name, List<Book> Books);

    internal sealed record Book(string Title, List<Author> Authors);

    /// <summary>The recursion starts below the root and behind a repeated type.</summary>
    internal sealed record Shelf(List<Address> Places, List<Address> Former, Folder Root);

    internal sealed record Extended(string Name)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; init; }
    }

    internal readonly record struct ExtendedValue(string Name)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; init; }
    }

    internal sealed record ExtendedOutput(string Name, Extended One, List<Extended> Many, Dictionary<string, Extended> Named, ExtendedValue? Value, Address Plain)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; init; }
    }
}
