using System.Text.Json.Serialization;

namespace Larasharp.Tests.Unit.Mcp;

[JsonSerializable(typeof(McpBadPrimitives.Unvalidated))]
[JsonSerializable(typeof(McpBadPrimitives.Patch))]
[JsonSerializable(typeof(McpBadPrimitives.Tree))]
[JsonSerializable(typeof(List<string>))]
internal sealed partial class McpBadJson : JsonSerializerContext;
