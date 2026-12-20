using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Text;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Mail.Transports;

public sealed class SmtpMailTransport : MailTransport
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    private readonly SmtpOptions options;
    private readonly MailAddress sender;
    private readonly TimeSpan timeout;

    public SmtpMailTransport(SmtpOptions options, string from)
        : this(options, from, DefaultTimeout)
    {
    }

    internal SmtpMailTransport(SmtpOptions options, string from, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        this.options = options;
        sender = MailValidator.ValidateAddress(from, nameof(from));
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

    private MailMessage BuildMessage(Email email)
    {
        var fromAddress = email.From is not null ? MailValidator.ValidateAddress(email.From, nameof(email)) : sender;
        var recipient = MailValidator.ValidateAddress(email.To, nameof(email));
        var message = new MailMessage(fromAddress, recipient) { Subject = email.Subject };
        PopulateBody(message, email);
        PopulateMetadata(message, email);
        PopulateAttachments(message, email);
        return message;
    }

    private static void PopulateBody(MailMessage message, Email email)
    {
        if (email.HtmlBody is null)
        {
            message.Body = email.Body;
            return;
        }
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(email.Body, Encoding.UTF8, MediaTypeNames.Text.Plain));
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(email.HtmlBody, Encoding.UTF8, MediaTypeNames.Text.Html));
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
    }

    private static void PopulateAttachments(MailMessage message, Email email)
    {
        foreach (var attachment in email.Attachments)
        {
            var stream = new MemoryStream(MailValidator.DecodeAttachment(attachment), writable: false);
            message.Attachments.Add(new Attachment(stream, attachment.FileName, attachment.ContentType));
        }
    }

    private SmtpClient CreateClient()
    {
        if (options.Username is not null || options.Password is not null)
        {
            if (!options.StartTls || string.IsNullOrWhiteSpace(options.Username)
                || options.Password is null || string.IsNullOrWhiteSpace(options.Password.Reveal()))
                throw new InvalidOperationException("SMTP authentication requires STARTTLS, a username and a password.");
        }
        var client = new SmtpClient(options.Host, options.Port) { EnableSsl = options.StartTls };
        if (options.Username is not null)
            client.Credentials = new NetworkCredential(options.Username, options.Password!.Reveal());
        return client;
    }
}
