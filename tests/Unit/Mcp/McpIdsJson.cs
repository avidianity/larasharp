using System.Text.Json.Serialization;

namespace Larasharp.Tests.Unit.Mcp;

[JsonSerializable(typeof(McpIds.Input))]
[JsonSerializable(typeof(McpIds.Output))]
[JsonSerializable(typeof(McpIds.Arguments))]
internal sealed partial class McpIdsJson : JsonSerializerContext;
