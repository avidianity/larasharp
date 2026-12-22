using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Events;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Mail;

public sealed class MailOverhaulTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SendGridSerializesRichEmailPayloadWithoutReflection()
    {
        var email = RichEmail();
        using var handler = new CaptureHandler(async (request, token) =>
        {
            var body = await request.Content!.ReadAsStringAsync(token).ConfigureAwait(true);
            var expected = JsonNode.Parse("""
                {
                  "personalizations": [{
                    "to": [{"email": "buyer@example.test"}],
                    "cc": [{"email": "cc@example.test"}],
                    "bcc": [{"email": "bcc@example.test"}]
                  }],
                  "from": {"email": "billing@example.test"},
                  "reply_to": {"email": "support@example.test"},
                  "subject": "Invoice #42",
                  "content": [
                    {"type": "text/plain", "value": "Plain body"},
                    {"type": "text/html", "value": "<p>HTML body</p>"}
                  ],
                  "attachments": [{
                    "content": "SGVsbG8=",
                    "type": "text/plain; charset=utf-8",
                    "filename": "note.txt"
                  }],
                  "headers": {
                    "X-Trace-Id": "abc-123"
                  }
                }
                """);
            Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(body)), body);
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        });
        using var client = new HttpClient(handler);
        var transport = new SendGridMailTransport(client, new Secret("test-key"), "default@example.test");
        await transport.SendAsync(email, Token);
    }

    [Fact]
    public async Task SmtpSendsRichMultipartEmailWithRecipientsHeadersAndAttachments()
    {
        var email = RichEmail();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var transport = new SmtpMailTransport(new SmtpOptions(endpoint.Address.ToString(), endpoint.Port, StartTls: false), "default@example.test");

        string mailFrom = "";
        List<string> recipients = [];
        string data = "";
        await Task.WhenAll(
            CaptureSmtpAsync(listener, (from, to, body) => (mailFrom, recipients, data) = (from, to, body), timeout.Token),
            transport.SendAsync(email, timeout.Token)).ConfigureAwait(true);

        Assert.Equal("MAIL FROM:<billing@example.test>", mailFrom);
        Assert.Equal(3, recipients.Count);
        Assert.Contains("RCPT TO:<buyer@example.test>", recipients);
        Assert.Contains("RCPT TO:<cc@example.test>", recipients);
        Assert.Contains("RCPT TO:<bcc@example.test>", recipients);
        Assert.DoesNotContain("bcc@example.test", data, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Reply-To: support@example.test", data, StringComparison.Ordinal);
        Assert.Contains("X-Trace-Id: abc-123", data, StringComparison.Ordinal);
        Assert.Contains("text/plain", data, StringComparison.Ordinal);
        Assert.Contains("text/html", data, StringComparison.Ordinal);
        Assert.Contains("note.txt", data, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValidatesEmailFieldsHeadersAndAttachmentsConsistently()
    {
        var transport = new ArrayMailTransport();
        await Assert.ThrowsAsync<ArgumentNullException>(() => transport.SendAsync(null!, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(new Email("buyer@example.test", "   ", "Body"), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(new Email("buyer@example.test", "Line1\r\nBcc: evil@example.test", "Body"), Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => transport.SendAsync(new Email("buyer@example.test", "Subj", null!), Token));
        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(new Email("buyer@example.test", "Subj", "Body") { From = "bad" }, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(new Email("buyer@example.test", "Subj", "Body") { ReplyTo = "bad" }, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => transport.SendAsync(new Email("buyer@example.test", "Subj", "Body") { Cc = null! }, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(new Email("buyer@example.test", "Subj", "Body") { Cc = ["bad"] }, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(new Email("buyer@example.test", "Subj", "Body") { Bcc = ["bad\n@example.test"] }, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(new Email("buyer@example.test", "Subj", "Body")
        {
            Headers = new Dictionary<string, string> { ["Bad Header"] = "v" },
        }, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(new Email("buyer@example.test", "Subj", "Body")
        {
            Headers = new Dictionary<string, string> { ["X-Test"] = "a\nb" },
        }, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(new Email("buyer@example.test", "Subj", "Body")
        {
            Attachments = [new EmailAttachment("../evil.txt", "text/plain", "SGVsbG8=")],
        }, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(new Email("buyer@example.test", "Subj", "Body")
        {
            Attachments = [new EmailAttachment("ok.txt", "not/a/valid/mime", "SGVsbG8=")],
        }, Token));
        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(new Email("buyer@example.test", "Subj", "Body")
        {
            Attachments = [new EmailAttachment("ok.txt", "text/plain", "%%%invalid-base64%%%")],
        }, Token));
        Assert.Throws<ArgumentNullException>(() => EmailAttachment.FromText("a.txt", null!));
        Assert.Empty(transport.Sent);
    }

    [Fact]
    public async Task MailManagerResolvesMailersQueuesStandaloneEmailsAndIntegratesWithMailFake()
    {
        var services = Larasharp.Tests.Unit.Events.EventDeferralTests.CreateEventServices("MAIL_MAILER=array");
        new MailServiceProvider().Register(services);

        var fake = MailFake.Register(services);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IMailManager>();
        Assert.Equal("array", manager.DefaultMailer);

        var direct = RichEmail();
        Assert.Equal(direct, RichEmail());
        Assert.Equal(direct.GetHashCode(), RichEmail().GetHashCode());
        Assert.False(direct.Equals(null));
        Assert.NotEqual(direct, direct with { To = "other@example.test" });
        Assert.NotEqual(direct, direct with { Subject = "Other" });
        Assert.NotEqual(direct, direct with { Body = "Other" });
        Assert.NotEqual(direct, direct with { HtmlBody = "<p>Other</p>" });
        Assert.NotEqual(direct, direct with { From = "other@example.test" });
        Assert.NotEqual(direct, direct with { ReplyTo = "other@example.test" });
        Assert.NotEqual(direct, direct with { Cc = ["other@example.test"] });
        Assert.NotEqual(direct, direct with { Bcc = ["other@example.test"] });
        Assert.NotEqual(direct, direct with { Attachments = [] });
        Assert.NotEqual(direct, direct with { Headers = new Dictionary<string, string>() });
        Assert.NotEqual(direct, direct with { Headers = new Dictionary<string, string> { ["X-Other"] = "abc-123" } });
        Assert.NotEqual(direct, direct with { Headers = new Dictionary<string, string> { ["X-Trace-Id"] = "other" } });
        await manager.SendAsync(direct, Token);
        fake.AssertSentTo("buyer@example.test");
        fake.AssertSentTo("CC@EXAMPLE.TEST");
        fake.AssertSentTo("bcc@example.test", m => m.Subject == "Invoice #42");
        fake.AssertNotSentTo("nobody@example.test");
        fake.AssertNotSentTo("buyer@example.test", m => m.Subject == "Other");
        fake.AssertSentTimes(1);
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotSentTo("buyer@example.test"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertSentTimes(2));

        // Queue on default mailer and on named mailer; MailFake captures queued messages without touching QueueManager.
        var queuedDefault = new Email("q1@example.test", "Queued 1", "Body 1");
        var queuedNamed = new Email("q2@example.test", "Queued 2", "Body 2");
        Assert.True(await manager.QueueAsync(queuedDefault, Token));
        Assert.True(await manager.QueueAsync(queuedNamed, new DispatchOptions { Queue = "mail" }, "smtp", Token));
        fake.AssertQueuedTo("q1@example.test");
        fake.AssertQueuedTo("q2@example.test");
        fake.AssertQueuedVia("smtp", m => m.Subject == "Queued 2");
        Assert.Equal(queuedNamed, Assert.Single(fake.QueuedVia("smtp")));
        fake.AssertSentCount(1);
        fake.AssertQueuedCount(2);
        fake.AssertOutgoingCount(3);

        Assert.Throws<ArgumentException>(() => manager.Mailer("   "));
        Assert.Throws<ArgumentException>(() => manager.Mailer("missing"));
        await Assert.ThrowsAsync<ArgumentException>(() => manager.QueueAsync(queuedDefault, new DispatchOptions(), "missing", Token));
    }

    [Fact]
    public async Task MailManagerWithoutQueueAndSendEmailJobFallbacksBehavePredictably()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Larasharp.Tests.Unit.Events.EventDeferralTests.LocalOptions("MAIL_MAILER=array"));
        new MailServiceProvider().Register(services);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IMailManager>();
        var email = new Email("buyer@example.test", "Hi", "Body");

        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.QueueAsync(email, Token));

        // Standalone SendEmailJob without IMailManager resolves unkeyed or keyed IMailTransport.
        var array = new ArrayMailTransport();
        var named = new ArrayMailTransport();
        await using var bareServices = new ServiceCollection()
            .AddSingleton<IMailTransport>(array)
            .AddKeyedSingleton<IMailTransport>("custom", named)
            .BuildServiceProvider();
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", new FakeQueueDriver())],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(MailOverhaulTests).Assembly),
            Atomics = new Larasharp.Framework.Queue.Locks.MemoryAtomicStore(new Clock()),
            Services = bareServices,
        });
        await queue.DispatchAsync(new SendEmailJob { Email = email }, Token);
        await queue.DispatchAsync(new SendEmailJob { Email = email with { Subject = "Named" }, Mailer = "custom" }, Token);
        var worker = new Worker(queue, new WorkerOptions { Tries = 1 });
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Single(array.Sent);
        Assert.Single(named.Sent);

        // Missing transport or unknown mailer fails cleanly.
        var emptyQueue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", new FakeQueueDriver())],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(MailOverhaulTests).Assembly),
            Atomics = new Larasharp.Framework.Queue.Locks.MemoryAtomicStore(new Clock()),
        });
        await emptyQueue.DispatchAsync(new SendEmailJob { Email = email }, Token);
        await emptyQueue.DispatchAsync(new SendEmailJob { Email = email, Mailer = "unknown" }, Token);
        var emptyWorker = new Worker(emptyQueue, new WorkerOptions { Tries = 1 });
        Assert.Equal(JobOutcome.Failed, await emptyWorker.RunNextAsync(Token));
        Assert.Equal(JobOutcome.Failed, await emptyWorker.RunNextAsync(Token));
    }

    [Fact]
    public void MailDispatchDetectsInheritedShouldQueueAttributeOnSubclasses()
    {
        var attr = MailDispatch.QueueAttributeOf(new DerivedQueuedMailable());
        Assert.NotNull(attr);
        Assert.Equal("mail", attr.Queue);
    }

    [ShouldQueue(Queue = "mail")]
    private abstract class BaseQueuedMailable : Mailable
    {
        public override Email Build(string? recipient = null) => new(recipient ?? "user@example.test", "Inherited", "Body");
    }

    private sealed class DerivedQueuedMailable : BaseQueuedMailable;

    private static Email RichEmail() => new("buyer@example.test", "Invoice #42", "Plain body")
    {
        HtmlBody = "<p>HTML body</p>",
        From = "billing@example.test",
        ReplyTo = "support@example.test",
        Cc = ["cc@example.test"],
        Bcc = ["bcc@example.test"],
        Attachments = [EmailAttachment.FromText("note.txt", "Hello")],
        Headers = new Dictionary<string, string> { ["X-Trace-Id"] = "abc-123" },
    };

    private static Task CaptureSmtpAsync(
        TcpListener listener, Action<string, List<string>, string> onCaptured, CancellationToken token) =>
        SmtpMailTransportTests.RunSmtpSessionAsync(listener, async (reader, writer) =>
        {
            var mailFrom = (await reader.ReadLineAsync(token).ConfigureAwait(false))!;
            await writer.WriteLineAsync("250 OK").ConfigureAwait(false);
            var recipients = new List<string>();
            string? line;
            while ((line = await reader.ReadLineAsync(token).ConfigureAwait(false)) is not null && line != "DATA")
            {
                recipients.Add(line);
                await writer.WriteLineAsync("250 OK").ConfigureAwait(false);
            }
            await writer.WriteLineAsync("354 Continue").ConfigureAwait(false);
            var lines = new List<string>();
            while ((line = await reader.ReadLineAsync(token).ConfigureAwait(false)) is not null && line != ".")
                lines.Add(line);
            await writer.WriteLineAsync("250 OK").ConfigureAwait(false);
            onCaptured(mailFrom, recipients, string.Join('\n', lines));
        }, token);

    private sealed class CaptureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
