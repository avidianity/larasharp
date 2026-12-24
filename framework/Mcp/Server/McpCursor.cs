using ModelContextProtocol;
using System.Buffers.Text;
using System.Text;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Encodes the last entry of a page, so any application server can serve the next page.</summary>
internal static class McpCursor
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string Encode(string key) => Base64Url.EncodeToString(Utf8.GetBytes(key));

    public static string? Decode(string? cursor)
    {
        if (cursor is null)
            return null;
        try
        {
            return Utf8.GetString(Base64Url.DecodeFromChars(cursor));
        }
        catch (Exception error) when (error is FormatException or ArgumentException)
        {
            throw new McpProtocolException("The cursor is invalid.", McpErrorCode.InvalidParams);
        }
    }
}
