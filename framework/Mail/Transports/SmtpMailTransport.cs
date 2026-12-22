using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Mail.Transports;

public sealed class SmtpMailTransport : MailTransport
{
    private const int ImplicitTlsPort = 465;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    private readonly SmtpOptions options;
    private readonly MailAddress sender;
    private readonly string? senderName;
    private readonly TimeSpan timeout;

    public SmtpMailTransport(SmtpOptions options, string from, string? fromName = null)
        : this(options, from, DefaultTimeout, fromName)
    {
    }

    internal SmtpMailTransport(SmtpOptions options, string from, TimeSpan timeout, string? fromName = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        if (options.Port == ImplicitTlsPort)
            throw new ArgumentException(
                "SMTP port 465 uses implicit TLS, which SmtpMailTransport does not support. Use a STARTTLS port such as 587.",
                nameof(options));
        this.options = options;
        sender = MailValidator.ValidateAddress(from, nameof(from));
        if (fromName is not null)
            MailValidator.ValidateSingleLine(fromName, nameof(fromName));
        senderName = fromName;
        this.timeout = timeout;
    }

    private protected override async Task DeliverAsync(Email email, IServiceProvider? services, CancellationToken cancellationToken)
    {
        using var message = BuildMessage(email);
        using var client = CreateClient();
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            await client.SendMailAsync(message, timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("SMTP request timed out.");
        }
    }

    internal MailMessage BuildMessage(Email email)
    {
        var rawFrom = email.From is not null ? MailValidator.ValidateAddress(email.From, nameof(email)) : sender;
        var displayName = email.FromName ?? senderName;
        var fromAddress = displayName is not null ? new MailAddress(rawFrom.Address, displayName) : rawFrom;
        var recipient = MailValidator.ValidateAddress(email.To, nameof(email));
        var message = new MailMessage(fromAddress, recipient) { Subject = email.Subject };
        try
        {
            foreach (var extra in email.AdditionalTo)
                message.To.Add(MailValidator.ValidateAddress(extra, nameof(email)));
            PopulateBodyAndAttachments(message, email);
            PopulateMetadata(message, email);
            return message;
        }
        catch
        {
            message.Dispose();
            throw;
        }
    }

    private static void PopulateBodyAndAttachments(MailMessage message, Email email)
    {
        if (email.HtmlBody is null)
        {
            message.Body = email.Body;
            foreach (var attachment in email.Attachments)
                AddStandardAttachment(message, attachment);
            return;
        }
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(email.Body, Encoding.UTF8, MediaTypeNames.Text.Plain));
        var htmlView = AlternateView.CreateAlternateViewFromString(email.HtmlBody, Encoding.UTF8, MediaTypeNames.Text.Html);
        message.AlternateViews.Add(htmlView);
        foreach (var attachment in email.Attachments)
        {
            if (attachment.ContentId is not null)
            {
                var stream = new MemoryStream(MailValidator.DecodeAttachment(attachment), writable: false);
                htmlView.LinkedResources.Add(new LinkedResource(stream, attachment.ContentType) { ContentId = attachment.ContentId });
                continue;
            }
            AddStandardAttachment(message, attachment);
        }
    }

    private static void AddStandardAttachment(MailMessage message, EmailAttachment attachment)
    {
        var stream = new MemoryStream(MailValidator.DecodeAttachment(attachment), writable: false);
        var item = new Attachment(stream, attachment.FileName, attachment.ContentType);
        if (attachment.ContentId is not null)
        {
            item.ContentId = attachment.ContentId;
            item.ContentDisposition!.Inline = true;
        }
        message.Attachments.Add(item);
    }

    private static void PopulateMetadata(MailMessage message, Email email)
    {
        if (email.ReplyTo is not null)
            message.ReplyToList.Add(MailValidator.ValidateAddress(email.ReplyTo, nameof(email)));
        foreach (var address in email.Cc)
            message.CC.Add(MailValidator.ValidateAddress(address, nameof(email)));
        foreach (var address in email.Bcc)
            message.Bcc.Add(MailValidator.ValidateAddress(address, nameof(email)));
        foreach (var (name, value) in email.Headers)
            message.Headers.Add(name, value);
        if (email.Tags.Count > 0)
            message.Headers.Add("X-Mail-Tag", string.Join(", ", email.Tags));
        foreach (var (key, value) in email.Metadata)
            message.Headers.Add($"X-Mail-Metadata-{key}", value);
    }

    private SmtpClient CreateClient()
    {
        if (options.Username is not null || options.Password is not null)
        {
            if (!options.StartTls || string.IsNullOrWhiteSpace(options.Username)
                || options.Password is null || string.IsNullOrWhiteSpace(options.Password.Reveal()))
                throw new InvalidOperationException("SMTP authentication requires STARTTLS, a username and a password.");
        }
        var credentials = options.Username is not null
            ? new NetworkCredential(options.Username, options.Password!.Reveal())
            : null;
        return new SmtpClient(options.Host, options.Port)
        {
            EnableSsl = options.StartTls,
            Credentials = credentials,
        };
    }
}
