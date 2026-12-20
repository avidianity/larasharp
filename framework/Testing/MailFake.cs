using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Testing;

/// <summary>Captures email sent directly or through a notification.</summary>
public sealed class MailFake : IMailTransport
{
    private readonly ConcurrentQueue<(object? Mailer, Email Email)> messages = new();

    public IReadOnlyList<Email> Sent => [.. messages.Select(item => item.Email)];

    /// <summary>Replace every registered default and named mailer after application registration.</summary>
    public static MailFake Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var fake = new MailFake();
        var transports = services.Where(item => item.ServiceType == typeof(IMailTransport)).ToArray();
        foreach (var item in transports)
            services.Remove(item);
        foreach (var key in transports.Where(item => item.IsKeyedService).Select(item => item.ServiceKey).Distinct())
            services.AddKeyedSingleton<IMailTransport>(key, (_, name) => new Named(fake, name));
        services.AddSingleton<IMailTransport>(fake);
        return fake;
    }

    public IReadOnlyList<Email> SentVia(string mailer) =>
        [.. messages.Where(item => Equals(item.Mailer, mailer)).Select(item => item.Email)];

    public Task SendAsync(Email email, CancellationToken cancellationToken) =>
        RecordAsync(null, email, cancellationToken);

    private Task RecordAsync(object? mailer, Email email, CancellationToken cancellationToken)
    {
        MailValidator.Validate(email);
        cancellationToken.ThrowIfCancellationRequested();
        messages.Enqueue((mailer, email));
        return Task.CompletedTask;
    }

    public void AssertSentTo(string address, Func<Email, bool>? filter = null) =>
        FakeCheck.That(Sent.Any(email => HasRecipient(email, address) && (filter is null || filter(email))),
            $"Expected mail for {address}.");

    public void AssertNotSentTo(string address, Func<Email, bool>? filter = null) =>
        FakeCheck.That(!Sent.Any(email => HasRecipient(email, address) && (filter is null || filter(email))),
            $"Unexpected mail for {address}.");

    public void AssertSentTimes(int times, Func<Email, bool>? filter = null)
    {
        var count = Sent.Count(email => filter is null || filter(email));
        FakeCheck.That(count == times, $"Expected {times} mail message(s), found {count}.");
    }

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
