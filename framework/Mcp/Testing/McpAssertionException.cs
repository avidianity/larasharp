using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Mcp.Testing;

/// <summary>Reports a failed assertion on an MCP test result.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "A failed assertion always has a message.")]
public sealed class McpAssertionException(string message, Exception? innerException = null) : Exception(message, innerException);
