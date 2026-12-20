using System.Net;
using System.Net.Mail;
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
        sender = ParseAddress(from, nameof(from));
        this.timeout = timeout;
    }

    private protected override async Task DeliverAsync(Email email, IServiceProvider? services, CancellationToken cancellationToken)
    {
        var recipient = ParseAddress(email.To, nameof(email));
        using var message = new MailMessage(sender, recipient)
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

    private static MailAddress ParseAddress(string address, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address, parameterName);
        if (!MailAddress.TryCreate(address, out var parsed) || parsed.Address != address)
            throw new ArgumentException("Email address must be a bare address.", parameterName);
        return parsed;
    }
}
