using System.Text.Json.Serialization;

namespace Larasharp.Tests.Unit.Mcp;

[JsonSerializable(typeof(McpShapes.AnyInput))]
[JsonSerializable(typeof(McpShapes.AnyOutput))]
[JsonSerializable(typeof(McpShapes.IgnoringOutput))]
[JsonSerializable(typeof(McpShapes.NestedInput))]
[JsonSerializable(typeof(McpShapes.ListArguments))]
[JsonSerializable(typeof(McpShapes.ObjectArguments))]
[JsonSerializable(typeof(McpShapes.MapArguments))]
internal sealed partial class McpShapesJson : JsonSerializerContext;
