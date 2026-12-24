using System.Text.Json.Serialization;

namespace Larasharp.Framework.Mcp.Schema;

[JsonSerializable(typeof(McpNoInput))]
internal sealed partial class McpJsonContext : JsonSerializerContext;
