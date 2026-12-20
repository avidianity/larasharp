using System.Net;
using System.Net.Mail;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Mail.Transports;

public sealed class SmtpMailTransport : MailTransport
{
    private readonly SmtpOptions options;
    private readonly MailAddress sender;

    public SmtpMailTransport(SmtpOptions options, string from)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.options = options;
        sender = new(from);
    }

    private protected override async Task DeliverAsync(Email email, IServiceProvider? services, CancellationToken cancellationToken)
    {
        using var message = new MailMessage(sender, new MailAddress(email.To))
        {
            Subject = email.Subject,
            Body = email.Body
        };
        using var client = new SmtpClient(options.Host, options.Port) { EnableSsl = options.StartTls };
        if (options.Username is not null || options.Password is not null)
        {
            if (!options.StartTls || string.IsNullOrWhiteSpace(options.Username)
                || options.Password is null || string.IsNullOrWhiteSpace(options.Password.Reveal()))
                throw new InvalidOperationException("SMTP authentication requires STARTTLS, a username and a password.");
            client.Credentials = new NetworkCredential(options.Username, options.Password.Reveal());
        }
        await client.SendMailAsync(message, cancellationToken).ConfigureAwait(false);
    }
}
