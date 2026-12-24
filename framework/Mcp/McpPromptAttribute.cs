namespace Larasharp.Framework.Mcp;

/// <summary>Names a prompt and describes when to use it.</summary>
public sealed class McpPromptAttribute(string name, string description) : McpPrimitiveAttribute(name, description);
