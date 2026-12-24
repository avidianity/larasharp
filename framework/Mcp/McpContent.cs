using ModelContextProtocol.Protocol;

namespace Larasharp.Framework.Mcp;

/// <summary>The text or binary content of a resource.</summary>
public sealed class McpContent
{
    private readonly string? text;
    private readonly ReadOnlyMemory<byte> bytes;
    private readonly string? mimeType;

    private McpContent(string? text, ReadOnlyMemory<byte> bytes, string? mimeType)
    {
        this.text = text;
        this.bytes = bytes;
        this.mimeType = mimeType;
    }

    /// <summary>Creates text content. The media type defaults to the one the resource declares.</summary>
    public static McpContent Text(string text, string? mimeType = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new(text, default, mimeType);
    }

    /// <summary>Creates binary content. The media type defaults to the one the resource declares.</summary>
    public static McpContent Bytes(ReadOnlyMemory<byte> bytes, string? mimeType = null) => new(null, bytes, mimeType);

    internal ResourceContents ToProtocol(string uri, string? declaredType)
    {
        var type = mimeType ?? declaredType;
        return text is null
            ? BlobResourceContents.FromBytes(bytes, uri, type)
            : new TextResourceContents { Uri = uri, MimeType = type, Text = text };
    }
}
