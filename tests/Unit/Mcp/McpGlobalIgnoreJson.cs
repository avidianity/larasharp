using System.Text.Json.Serialization;

namespace Larasharp.Tests.Unit.Mcp;

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(McpShapes.GlobalOutput))]
internal sealed partial class McpGlobalIgnoreJson : JsonSerializerContext;
