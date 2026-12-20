using Larasharp.Framework.Mail.Contracts;
using System.Net;
using System.Net.Mail;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Mail.Transports;

public sealed class SmtpMailTransport(SmtpOptions options, string from) : IMailTransport
{
    private readonly MailAddress sender = new(from);

    public async Task SendAsync(Email email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);
        cancellationToken.ThrowIfCancellationRequested();
        using var message = new MailMessage(sender, new MailAddress(email.To))
        {
            Subject = email.Subject,
            Body = email.Body
        };
        using var client = new SmtpClient(options.Host, options.Port) { EnableSsl = options.StartTls };
        if (options.Username is not null || options.Password is not null)
        {
            if (!options.StartTls || options.Username is null || options.Password is null)
                throw new InvalidOperationException("SMTP authentication requires STARTTLS, a username and a password.");
            client.Credentials = new NetworkCredential(options.Username, options.Password.Reveal());
        }
        await client.SendMailAsync(message, cancellationToken).ConfigureAwait(false);
    }
}
