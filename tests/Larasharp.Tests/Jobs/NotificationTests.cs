using Larasharp.Platform.Jobs;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Larasharp.Tests.Jobs;

internal sealed class InvoiceReady : Notification
{
    public required DateTimeOffset DueAt { get; init; }

    public override IReadOnlyList<string> Via(Recipient recipient)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        return [.. new[] { recipient.Email is null ? null : Mail, recipient.Phone is null ? null : Text }.OfType<string>()];
    }

    public override MailMessage ToMail(Recipient recipient, NotificationFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        return new MailMessage("Invoice ready", $"Due {format.DateTime(DueAt)}");
    }

    public override TextMessage ToText(Recipient recipient, NotificationFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);
        return new TextMessage($"Invoice due {format.DateTime(DueAt)}");
    }
}

internal sealed class CapturingLogger : ILogger
{
    public List<string> Lines { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        Lines.Add(formatter(state, exception));
    }
}

public sealed class NotificationTests
{
    private static readonly DateTimeOffset Due = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => Harness.Token;

    [Fact]
    public Task QueuesOneJobPerChosenChannel() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var fake = new QueueFake(JobRegistry.Discover(typeof(Harness).Assembly));
        var notify = new Notifier(harness.Manager(fake), new Dispatch());
        await notify.SendAsync(new Recipient("a") { Email = "a@example.test" }, new InvoiceReady { DueAt = Due }, Token).ConfigureAwait(true);
        await notify.SendAsync(new Recipient("b") { Email = "b@example.test", Phone = "+15550100" }, new InvoiceReady { DueAt = Due }, Token)
            .ConfigureAwait(true);
        Assert.Equal(["mail", "mail", "text"], fake.Pushed<SendNotificationJob>().Select(job => job.Channel));
        fake.AssertPushed<SendNotificationJob>(job => job.Recipient.Id == "b" && job.Channel == Notification.Text);
        Assert.Throws<InvalidOperationException>(fake.AssertNothingPushed);
    });

    [Fact]
    public Task RendersInTheRecipientTimeZoneAndCapturesInTheArrayDriver() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var transport = (ArrayTransport)NotificationTransports.Create("array", new CapturingLogger());
        harness.Register(typeof(INotificationTransport), transport);
        var notify = new Notifier(harness.Manager(), new Dispatch { Connection = "sync" });
        var recipient = new Recipient("r") { Email = "r@example.test", Phone = "+15550101", TimeZone = "Asia/Jerusalem" };
        await notify.SendAsync(recipient, new InvoiceReady { DueAt = Due }, Token).ConfigureAwait(true);
        Assert.Equal(
            [
                new Delivery(typeof(InvoiceReady).FullName!, "mail", recipient, "r@example.test", "Invoice ready", "Due 2026-12-20 12:00"),
                new Delivery(typeof(InvoiceReady).FullName!, "text", recipient, "+15550101", "", "Invoice due 2026-12-20 12:00"),
            ],
            transport.SentTo<InvoiceReady>(recipient));
    });

    [Fact]
    public Task WritesToTheLogByDefaultAndRefusesRealDelivery() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var logger = new CapturingLogger();
        harness.Register(typeof(INotificationTransport), NotificationTransports.Create("log", logger));
        var notify = new Notifier(harness.Manager(), new Dispatch { Connection = "sync" });
        await notify.SendAsync(new Recipient("l") { Email = "l@example.test" }, new InvoiceReady { DueAt = Due }, Token).ConfigureAwait(true);
        var line = Assert.Single(logger.Lines);
        Assert.Contains("l@example.test: Invoice ready", line, StringComparison.Ordinal);
        Assert.Contains("Due 2026-12-20 10:00", line, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => NotificationTransports.Create("legacy", logger));
    });
}
