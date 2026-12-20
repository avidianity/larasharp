using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Channels;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Messages;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Notifications;

public sealed class NotificationChannelTests
{
    private static readonly NotificationFormat Format = new(TimeZoneInfo.Utc);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsMissingOrWhitespaceEmailRoute(string? email)
    {
        var recipient = new Recipient("user-1") { Email = email, Phone = "+15550100" };
        var error = Assert.Throws<InvalidOperationException>(() =>
            NotificationChannel.Mail.Render(new SampleNotification(), recipient, Format));
        Assert.Contains("user-1", error.Message, StringComparison.Ordinal);
        Assert.Contains(Notification.Mail, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsMissingOrWhitespacePhoneRoute(string? phone)
    {
        var recipient = new Recipient("user-2") { Email = "user@example.test", Phone = phone };
        var error = Assert.Throws<InvalidOperationException>(() =>
            NotificationChannel.Text.Render(new SampleNotification(), recipient, Format));
        Assert.Contains("user-2", error.Message, StringComparison.Ordinal);
        Assert.Contains(Notification.Text, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsUnsupportedNotificationForms()
    {
        var recipient = new Recipient("user-3") { Email = "user@example.test", Phone = "+15550100" };
        var notification = new BareNotification();
        Assert.Throws<NotSupportedException>(() => NotificationChannel.Mail.Render(notification, recipient, Format));
        Assert.Throws<NotSupportedException>(() => NotificationChannel.Text.Render(notification, recipient, Format));
    }

    [Fact]
    public async Task RejectsUnknownNotificationChannel()
    {
        var registry = new JobRegistry().Add(typeof(SampleNotification), typeof(SendNotificationJob));
        await using var services = new ServiceCollection()
            .AddSingleton<INotificationTransport>(new ArrayTransport(new ArrayMailTransport()))
            .BuildServiceProvider();
        var setup = new QueueSetup
        {
            Connections = [new QueueConnection("sync", new NullQueueDriver())],
            Default = "sync",
            Registry = registry,
            Atomics = new MemoryAtomicStore(new Clock()),
            Services = services,
        };
        var runtime = new JobRuntime(setup);
        var job = new SendNotificationJob
        {
            Channel = "carrier-pigeon",
            Recipient = new Recipient("user-4") { Email = "user@example.test" },
            Notification = JobRegistry.NameOf(typeof(SampleNotification)),
            Data = JobRegistry.Serialize(new SampleNotification()),
        };
        var payload = new JobPayload
        {
            Id = Guid.NewGuid(),
            Job = JobRegistry.NameOf(typeof(SendNotificationJob)),
            Data = JobRegistry.Serialize(job),
        };
        var token = TestContext.Current.CancellationToken;
        var context = new JobContext(payload, "sync", runtime, token);
        var error = await Assert.ThrowsAsync<NotSupportedException>(() => job.HandleAsync(context, token));
        Assert.Contains("carrier-pigeon", error.Message, StringComparison.Ordinal);
    }

    private sealed class SampleNotification : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Mail, Text];
        public override MailMessage ToMail(Recipient recipient, NotificationFormat format) => new("Subject", "Body");
        public override TextMessage ToText(Recipient recipient, NotificationFormat format) => new("Body");
    }

    private sealed class BareNotification : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => [Mail];
    }
}
