using System.Text.Json.Serialization;

namespace Larasharp.Tests.McpHost;

[JsonSerializable(typeof(FindOrderInput))]
[JsonSerializable(typeof(FindOrderOutput))]
[JsonSerializable(typeof(CallerOutput))]
[JsonSerializable(typeof(SummarizeInput))]
internal sealed partial class HostJson : JsonSerializerContext;
