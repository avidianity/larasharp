using System.Text;

namespace Larasharp.Framework.Mail;

/// <summary>An email attachment encoded as Base64 for transport and queue serialization.</summary>
public sealed record EmailAttachment(string FileName, string ContentType, string Base64Content)
{
    /// <summary>Gets an optional Content-ID marking this attachment as an inline <c>cid:</c> resource.</summary>
    public string? ContentId { get; init; }

    /// <summary>Creates an attachment from raw bytes.</summary>
    public static EmailAttachment FromBytes(string fileName, string contentType, ReadOnlySpan<byte> content, string? contentId = null) =>
        new(fileName, contentType, Convert.ToBase64String(content)) { ContentId = contentId };

    /// <summary>Creates a UTF-8 text attachment.</summary>
    public static EmailAttachment FromText(string fileName, string content, string contentType = "text/plain; charset=utf-8")
    {
        ArgumentNullException.ThrowIfNull(content);
        return FromBytes(fileName, contentType, Encoding.UTF8.GetBytes(content));
    }

    /// <summary>Creates an attachment by reading a local file.</summary>
    public static EmailAttachment FromFile(string path, string? fileName = null, string? contentType = null, string? contentId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var bytes = File.ReadAllBytes(path);
        return FromBytes(fileName ?? Path.GetFileName(path), contentType ?? "application/octet-stream", bytes, contentId);
    }

    /// <summary>Creates an attachment by reading all remaining bytes from <paramref name="stream"/>.</summary>
    public static EmailAttachment FromStream(string fileName, string contentType, Stream stream, string? contentId = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return FromBytes(fileName, contentType, buffer.GetBuffer().AsSpan(0, (int)buffer.Length), contentId);
    }

    /// <summary>Returns a copy marked as an inline attachment with the given Content-ID.</summary>
    public EmailAttachment Inline(string contentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentId);
        return this with { ContentId = contentId };
    }
}
