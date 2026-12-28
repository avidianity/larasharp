using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Tests.Support.Notifications;
using Xunit;

namespace Larasharp.Tests.Unit.Notifications;

public sealed class LogTransportTests
{
    [Fact]
    public async Task RoutesOnlyMailToConfiguredMailer()
    {
        var logger = new CapturingLogger();
        var mailer = new ArrayMailTransport();
        var transport = new LogTransport(logger, mailer);
        var token = TestContext.Current.CancellationToken;
        var mail = new Delivery("invoice", Notification.Mail, new Recipient("1"), "buyer@example.test", "Invoice", "Paid");
        await transport.SendAsync(mail, token);
        Assert.Empty(logger.Lines);
        await transport.SendAsync(mail with { Channel = Notification.Text, Route = "1234" }, token);
        Assert.Equal(new Email(mail.Route, mail.Subject, mail.Body), Assert.Single(mailer.Sent));
        var line = Assert.Single(logger.Lines);
        Assert.Contains(mail.Notification, line, StringComparison.Ordinal);
        Assert.Contains(Notification.Text, line, StringComparison.Ordinal);
        Assert.DoesNotContain("1234", line, StringComparison.Ordinal);
        Assert.DoesNotContain(mail.Subject, line, StringComparison.Ordinal);
        Assert.DoesNotContain(mail.Body, line, StringComparison.Ordinal);
    }
}
