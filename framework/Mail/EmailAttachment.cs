using System.Text;

namespace Larasharp.Framework.Mail;

/// <summary>An email attachment encoded as Base64 for transport and queue serialization.</summary>
public sealed record EmailAttachment(string FileName, string ContentType, string Base64Content)
{
    /// <summary>Creates an attachment from raw bytes.</summary>
    public static EmailAttachment FromBytes(string fileName, string contentType, ReadOnlySpan<byte> content) =>
        new(fileName, contentType, Convert.ToBase64String(content));

    /// <summary>Creates a UTF-8 text attachment.</summary>
    public static EmailAttachment FromText(string fileName, string content, string contentType = "text/plain; charset=utf-8")
    {
        ArgumentNullException.ThrowIfNull(content);
        return FromBytes(fileName, contentType, Encoding.UTF8.GetBytes(content));
    }
}
