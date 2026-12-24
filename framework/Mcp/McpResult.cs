using ModelContextProtocol.Protocol;

namespace Larasharp.Framework.Mcp;

/// <summary>The result of a tool call: content blocks, or an error the model can read and correct.</summary>
public sealed class McpResult
{
    private McpResult(IReadOnlyList<ContentBlock> content, bool isError)
    {
        Content = content;
        IsError = isError;
    }

    /// <summary>Gets the content blocks sent to the client.</summary>
    public IReadOnlyList<ContentBlock> Content { get; }

    /// <summary>Gets a value indicating whether the call failed.</summary>
    public bool IsError { get; }

    /// <summary>Creates a text result.</summary>
    public static McpResult Text(string text) => new([TextBlock(text)], isError: false);

    /// <summary>Creates an error result. The model reads the message, so say how to correct the call.</summary>
    public static McpResult Error(string message) => new([TextBlock(message)], isError: true);

    /// <summary>Creates an image result from raw bytes.</summary>
    public static McpResult Image(ReadOnlyMemory<byte> bytes, string mimeType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mimeType);
        return new([ImageContentBlock.FromBytes(bytes, mimeType)], isError: false);
    }

    /// <summary>Creates a result from several content blocks.</summary>
    public static McpResult From(params IEnumerable<ContentBlock> content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return new([.. content], isError: false);
    }

    internal CallToolResult ToProtocol() => new() { Content = [.. Content], IsError = IsError };

    private static TextContentBlock TextBlock(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new TextContentBlock { Text = text };
    }
}
