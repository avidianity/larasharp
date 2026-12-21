using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Testing;

/// <summary>Captures email sent directly or through a notification.</summary>
public sealed class MailFake : IMailTransport
{
    private readonly ConcurrentQueue<(object? Mailer, Email Email)> messages = new();

    /// <summary>Gets all captured emails in order.</summary>
    public IReadOnlyList<Email> Sent => [.. messages.Select(item => item.Email)];

    /// <summary>Replace every registered default and named mailer after application registration.</summary>
    public static MailFake Register(IServiceCollection services)
    {
        var fake = new MailFake();
        FakeRegistration.ReplaceService<IMailTransport>(services, fake, name => new Named(fake, name));
        return fake;
    }

    /// <summary>Lists emails explicitly sent through the named mailer.</summary>
    public IReadOnlyList<Email> SentVia(string mailer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mailer);
        return [.. messages.Where(item => Equals(item.Mailer, mailer)).Select(item => item.Email)];
    }

    /// <inheritdoc />
    public Task SendAsync(Email email, CancellationToken cancellationToken) =>
        RecordAsync(null, email, cancellationToken);

    private Task RecordAsync(object? mailer, Email email, CancellationToken cancellationToken)
    {
        MailValidator.Validate(email);
        cancellationToken.ThrowIfCancellationRequested();
        messages.Enqueue((mailer, email));
        return Task.CompletedTask;
    }

    /// <summary>Throws unless a matching email was sent.</summary>
    public void AssertSent(Func<Email, bool>? filter = null) =>
        FakeCheck.That(Sent.Any(email => filter is null || filter(email)), "Expected mail to be sent.");

    /// <summary>Throws if a matching email was sent.</summary>
    public void AssertNotSent(Func<Email, bool>? filter = null) =>
        FakeCheck.That(!Sent.Any(email => filter is null || filter(email)), "Unexpected mail was sent.");

    /// <summary>Throws unless a matching email was sent via the named mailer.</summary>
    public void AssertSentVia(string mailer, Func<Email, bool>? filter = null) =>
        FakeCheck.That(SentVia(mailer).Any(email => filter is null || filter(email)),
            $"Expected mail via '{mailer}'.");

    /// <summary>Throws unless a matching email was sent to the address (To, Cc, or Bcc).</summary>
    public void AssertSentTo(string address, Func<Email, bool>? filter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        FakeCheck.That(Sent.Any(email => HasRecipient(email, address) && (filter is null || filter(email))),
            $"Expected mail for {address}.");
    }

    /// <summary>Throws if a matching email was sent to the address (To, Cc, or Bcc).</summary>
    public void AssertNotSentTo(string address, Func<Email, bool>? filter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        FakeCheck.That(!Sent.Any(email => HasRecipient(email, address) && (filter is null || filter(email))),
            $"Unexpected mail for {address}.");
    }

    /// <summary>Throws unless matching emails were sent the exact number of times.</summary>
    public void AssertSentTimes(int times, Func<Email, bool>? filter = null)
    {
        var count = Sent.Count(email => filter is null || filter(email));
        FakeCheck.That(count == times, $"Expected {times} mail message(s), found {count}.");
    }

    /// <summary>Throws if any email was sent.</summary>
    public void AssertNothingSent() =>
        FakeCheck.That(Sent.Count == 0, "Expected no mail.");

    private static bool HasRecipient(Email email, string address) =>
        string.Equals(email.To, address, StringComparison.OrdinalIgnoreCase)
        || email.Cc.Any(item => string.Equals(item, address, StringComparison.OrdinalIgnoreCase))
        || email.Bcc.Any(item => string.Equals(item, address, StringComparison.OrdinalIgnoreCase));

    private sealed class Named(MailFake fake, object? mailer) : IMailTransport
    {
        public Task SendAsync(Email email, CancellationToken cancellationToken) =>
            fake.RecordAsync(mailer, email, cancellationToken);
    }
}
