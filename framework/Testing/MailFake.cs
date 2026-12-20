using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Mail;

namespace Larasharp.Framework.Testing;

/// <summary>Captures email sent directly or through a notification.</summary>
public sealed class MailFake : IMailTransport
{
    private readonly ArrayMailTransport messages = new();

    public IReadOnlyList<Email> Sent => messages.Sent;

    public Task SendAsync(Email email, CancellationToken cancellationToken) =>
        messages.SendAsync(email, cancellationToken);

    public void AssertSentTo(string address, Func<Email, bool>? filter = null) =>
        FakeCheck.That(Sent.Any(email => email.To == address && (filter is null || filter(email))),
            $"Expected mail for {address}.");

    public void AssertNothingSent() =>
        FakeCheck.That(Sent.Count == 0, "Expected no mail.");
}
