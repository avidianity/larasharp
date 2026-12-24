using System.Text.Json.Serialization;

namespace Larasharp.Tests.Unit.Mcp;

[JsonSerializable(typeof(McpRepeats.ThreeUses))]
[JsonSerializable(typeof(McpRepeats.Maps))]
[JsonSerializable(typeof(McpRepeats.Nested))]
[JsonSerializable(typeof(McpRepeats.Author))]
[JsonSerializable(typeof(McpRepeats.Shelf))]
[JsonSerializable(typeof(McpRepeats.ExtendedOutput))]
internal sealed partial class McpRepeatsJson : JsonSerializerContext;
