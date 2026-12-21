using Larasharp.Framework.Mail;

namespace Larasharp.Framework.Notifications.Messages;

/// <summary>A rendered email notification.</summary>
/// <param name="Subject">The subject.</param>
/// <param name="Body">The plain text body.</param>
public sealed record MailMessage(string Subject, string Body) : EmailContent(Subject, Body)
{
    internal bool HasExtendedFields =>
        HtmlBody is not null || From is not null || FromName is not null || ReplyTo is not null
        || Cc.Count > 0 || Bcc.Count > 0 || Attachments.Count > 0
        || Headers.Count > 0 || Tags.Count > 0 || Metadata.Count > 0;

    internal Email ToEmail(string route) => new(route, Subject, Body)
    {
        HtmlBody = HtmlBody,
        From = From,
        FromName = FromName,
        ReplyTo = ReplyTo,
        Cc = Cc,
        Bcc = Bcc,
        Attachments = Attachments,
        Headers = Headers,
        Tags = Tags,
        Metadata = Metadata,
    };
}
