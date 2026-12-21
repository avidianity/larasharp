using System.Net.Mail;
using System.Net.Mime;

namespace Larasharp.Framework.Mail;

internal static class MailValidator
{
    public static void Validate(Email email)
    {
        ArgumentNullException.ThrowIfNull(email);
        _ = ValidateAddress(email.To, nameof(email));
        ValidateAddresses(email.AdditionalTo, nameof(email));
        ArgumentException.ThrowIfNullOrWhiteSpace(email.Subject, nameof(email));
        ValidateHeaderValue(email.Subject, nameof(email));
        ArgumentNullException.ThrowIfNull(email.Body, nameof(email));
        if (email.From is not null)
            _ = ValidateAddress(email.From, nameof(email));
        if (email.FromName is not null)
            ValidateHeaderValue(email.FromName, nameof(email));
        if (email.ReplyTo is not null)
            _ = ValidateAddress(email.ReplyTo, nameof(email));
        ValidateAddresses(email.Cc, nameof(email));
        ValidateAddresses(email.Bcc, nameof(email));
        ValidateAttachments(email.Attachments);
        ValidateHeaders(email.Headers);
        ValidateTags(email.Tags);
        ValidateMetadata(email.Metadata);
    }

    public static MailAddress ValidateAddress(string address, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address, parameterName);
        if (HasLineBreak(address) || !MailAddress.TryCreate(address, out var parsed) || parsed.Address != address)
            throw new ArgumentException("Email address must be a bare address.", parameterName);
        return parsed;
    }

    public static void ValidateSingleLine(string value, string parameterName) =>
        ValidateHeaderValue(value, parameterName);

    public static byte[] DecodeAttachment(EmailAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        ArgumentException.ThrowIfNullOrWhiteSpace(attachment.FileName);
        if (HasLineBreak(attachment.FileName) || attachment.FileName.AsSpan().IndexOfAny('/', '\\') >= 0)
            throw new ArgumentException("Attachment file name contains invalid characters.", nameof(attachment));
        if (attachment.ContentId is not null)
        {
            if (string.IsNullOrWhiteSpace(attachment.ContentId) || HasLineBreak(attachment.ContentId)
                || attachment.ContentId.Any(char.IsWhiteSpace))
                throw new ArgumentException("Attachment Content-ID must not contain whitespace or line breaks.", nameof(attachment));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(attachment.ContentType);
        ValidateHeaderValue(attachment.ContentType, nameof(attachment));
        try
        {
            _ = new ContentType(attachment.ContentType);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("Attachment content type is invalid.", nameof(attachment), exception);
        }
        ArgumentNullException.ThrowIfNull(attachment.Base64Content);
        try
        {
            return Convert.FromBase64String(attachment.Base64Content);
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("Attachment content must be valid Base64.", nameof(attachment), exception);
        }
    }

    private static void ValidateAddresses(IReadOnlyList<string> addresses, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(addresses, parameterName);
        foreach (var address in addresses)
            _ = ValidateAddress(address, parameterName);
    }

    private static void ValidateAttachments(IReadOnlyList<EmailAttachment> attachments)
    {
        ArgumentNullException.ThrowIfNull(attachments);
        foreach (var attachment in attachments)
            _ = DecodeAttachment(attachment);
    }

    private static void ValidateHeaders(IReadOnlyDictionary<string, string> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        foreach (var (name, value) in headers)
        {
            ValidateHeaderName(name);
            ValidateHeaderValue(value, nameof(headers));
        }
    }

    private static void ValidateTags(IReadOnlyList<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        foreach (var tag in tags)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(tag, nameof(tags));
            ValidateHeaderValue(tag, nameof(tags));
        }
    }

    private static void ValidateMetadata(IReadOnlyDictionary<string, string> metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        foreach (var (key, value) in metadata)
        {
            ValidateHeaderName(key);
            ValidateHeaderValue(value, nameof(metadata));
        }
    }

    private static void ValidateHeaderName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        foreach (var ch in name)
        {
            if (ch is < '!' or > '~' or ':')
                throw new ArgumentException("Header name contains invalid characters.", nameof(name));
        }
    }

    private static void ValidateHeaderValue(string value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        if (HasLineBreak(value))
            throw new ArgumentException("Header value must not contain line breaks.", parameterName);
    }

    private static bool HasLineBreak(string value) =>
        value.AsSpan().IndexOfAny('\r', '\n') >= 0;
}
