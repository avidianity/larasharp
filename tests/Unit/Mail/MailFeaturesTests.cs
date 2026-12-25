using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Events;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Mail;

public sealed class MailFeaturesTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void ParsesAndValidatesMailOptionsForPoolsDisplayNameAndGlobals()
    {
        using var valid = new Fixture();
        File.AppendAllText(valid.PathName, """

            MAIL_MAILER=failover
            MAIL_FAILOVER_MAILERS=array,log
            MAIL_ROUNDROBIN_MAILERS=array,log
            MAIL_FROM_ADDRESS=noreply@example.test
            MAIL_FROM_NAME=Larasharp App
            MAIL_ALWAYS_TO=staging@example.test
            MAIL_ALWAYS_REPLY_TO=reply@example.test
            """);
        var mail = ApplicationOptions.Load(valid.PathName).Settings.Get<MailSettings>();
        Assert.Equal("failover", mail.Mailer);
        Assert.Equal("noreply@example.test", mail.From);
        Assert.Equal("Larasharp App", mail.FromName);
        Assert.Equal("staging@example.test", mail.AlwaysTo);
        Assert.Equal("reply@example.test", mail.AlwaysReplyTo);
        Assert.Equal(["array", "log"], mail.FailoverMailers);
        Assert.Equal(["array", "log"], mail.RoundRobinMailers);

        AssertInvalid("MAIL_MAILER=", "MAIL_MAILER is required.");
        AssertInvalid("MAIL_MAILER=smtp", "MAIL_FROM_ADDRESS is required.");
        AssertInvalid("MAIL_FROM_ADDRESS=a@example.test\nMAIL_MAILER=sendgrid", "SENDGRID_API_KEY is required.");
        AssertInvalid("MAIL_USERNAME=a\nMAIL_FROM_ADDRESS=a@example.test\nMAIL_HOST=localhost", "MAIL_PASSWORD is required.");
        AssertInvalid("MAIL_STARTTLS=false\nMAIL_HOST=localhost\nMAIL_USERNAME=a\nMAIL_FROM_ADDRESS=a@example.test", "MAIL_STARTTLS must be true when MAIL_USERNAME or MAIL_PASSWORD is set.");
        AssertInvalid("MAIL_MAILER=failover", "MAIL_FAILOVER_MAILERS is required.");
        AssertInvalid("MAIL_MAILER=failover\nMAIL_FAILOVER_MAILERS=failover", "MAIL_FAILOVER_MAILERS must not contain 'failover'.");
        AssertInvalid("MAIL_MAILER=failover\nMAIL_FAILOVER_MAILERS=array,array", "MAIL_FAILOVER_MAILERS must not contain a mailer twice.");
        AssertInvalid("MAIL_MAILER=roundrobin", "MAIL_ROUNDROBIN_MAILERS is required.");
        AssertInvalid("MAIL_MAILER=roundrobin\nMAIL_ROUNDROBIN_MAILERS=roundrobin", "MAIL_ROUNDROBIN_MAILERS must not contain 'roundrobin'.");
        AssertInvalid("MAIL_FAILOVER_MAILERS=roundrobin\nMAIL_ROUNDROBIN_MAILERS=failover", "MAIL_FAILOVER_MAILERS and MAIL_ROUNDROBIN_MAILERS must not contain each other.");
        AssertInvalid("MAIL_ALWAYS_TO=not-an-email", "MAIL_ALWAYS_TO must be an email address without a name.");
        AssertInvalid("MAIL_ALWAYS_REPLY_TO=Name <bad@example.test>", "MAIL_ALWAYS_REPLY_TO must be an email address without a name.");
        AssertInvalid("MAIL_FAILOVER_MAILERS=array,bad name", "MAIL_FAILOVER_MAILERS must be a list of mailer names, separated by commas.");
        AssertInvalid("MAIL_MAILER=failover\nMAIL_FAILOVER_MAILERS=array,,log", "MAIL_FAILOVER_MAILERS must be a list of mailer names, separated by commas.");
        AssertInvalid("MAIL_FAILOVER_MAILERS=,", "MAIL_FAILOVER_MAILERS must be a list of mailer names, separated by commas.");
        AssertInvalid("MAIL_MAILER=failover\nMAIL_FAILOVER_MAILERS=smtp,log", "MAIL_FROM_ADDRESS is required.");
        AssertInvalid("MAIL_MAILER=roundrobin\nMAIL_ROUNDROBIN_MAILERS=sendgrid,log\nMAIL_FROM_ADDRESS=a@example.test", "SENDGRID_API_KEY is required.");
    }

    [Fact]
    public async Task RichAttachmentsTagsMetadataAndValidationWorkAcrossSmtpAndSendGrid()
    {
        using var workspace = new TempWorkspace();
        var tempFile = workspace.WriteFile("attachment.txt", "file-bytes");

        var fromFile = EmailAttachment.FromFile(tempFile);
        Assert.Equal(Path.GetFileName(tempFile), fromFile.FileName);
        Assert.Equal("application/octet-stream", fromFile.ContentType);

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("png-data"));
        var inline = EmailAttachment.FromStream("logo.png", "image/png", stream).Inline("logo-cid");
        Assert.Equal("logo-cid", inline.ContentId);

        var email = new Email("a@example.test", "Welcome", "Plain")
        {
            AdditionalTo = ["b@example.test"],
            HtmlBody = "<p><img src=\"cid:logo-cid\"/></p>",
            From = "team@example.test",
            FromName = "Billing Team",
            Attachments = [fromFile, inline],
            Tags = ["onboarding", "vip"],
            Metadata = new Dictionary<string, string> { ["order_id"] = "9001" },
        };
        Assert.Equal(["a@example.test", "b@example.test"], email.AllTo);
        Assert.NotEqual(email, email with { AdditionalTo = ["c@example.test"] });
        Assert.NotEqual(email, email with { FromName = "Other" });
        Assert.NotEqual(email, email with { Tags = ["other"] });
        Assert.NotEqual(email, email with { Metadata = new Dictionary<string, string> { ["order_id"] = "2" } });

        // SendGrid payload includes from.name, multiple To, inline disposition/content_id, categories, custom_args.
        string capturedJson = "";
        using var handler = new DelegateHandler(async (request, token) =>
        {
            capturedJson = await request.Content!.ReadAsStringAsync(token).ConfigureAwait(true);
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        });
        using var client = new HttpClient(handler);
        var sendGrid = new SendGridMailTransport(client, new Secret("sg-key"), "fallback@example.test", "Fallback Name");
        await sendGrid.SendAsync(email, Token).ConfigureAwait(true);
        var json = JsonNode.Parse(capturedJson)!.AsObject();
        Assert.Equal("Billing Team", json["from"]!["name"]!.GetValue<string>());
        Assert.Equal(2, json["personalizations"]![0]!["to"]!.AsArray().Count);
        Assert.Equal("inline", json["attachments"]![1]!["disposition"]!.GetValue<string>());
        Assert.Equal("logo-cid", json["attachments"]![1]!["content_id"]!.GetValue<string>());
        Assert.Equal(["onboarding", "vip"], json["categories"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
        Assert.Equal("9001", json["custom_args"]!["order_id"]!.GetValue<string>());

        // SMTP delivers multiple To, display name, inline LinkedResource, tags, and metadata headers.
        await AssertSmtpCapturesAsync(email, (recipients, data) =>
        {
            Assert.Contains("RCPT TO:<a@example.test>", recipients);
            Assert.Contains("RCPT TO:<b@example.test>", recipients);
            Assert.Contains("Billing Team", data, StringComparison.Ordinal);
            Assert.Contains("logo-cid", data, StringComparison.Ordinal);
            Assert.Contains("X-Mail-Tag: onboarding, vip", data, StringComparison.Ordinal);
            Assert.Contains("X-Mail-Metadata-order_id: 9001", data, StringComparison.Ordinal);
        }).ConfigureAwait(true);

        // Plain-text email with inline attachment also works cleanly on SMTP.
        var textInline = new Email("a@example.test", "Text", "Plain") { Attachments = [inline] };
        await AssertSmtpCapturesAsync(textInline, (_, data) =>
            Assert.Contains("logo-cid", data, StringComparison.Ordinal)).ConfigureAwait(true);

        // Validation rejects bad FromName, AdditionalTo, ContentId, Tags, Metadata.
        var array = new ArrayMailTransport();
        await Assert.ThrowsAsync<ArgumentException>(() => array.SendAsync(email with { FromName = "bad\nname" }, Token)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => array.SendAsync(email with { AdditionalTo = ["invalid"] }, Token)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => array.SendAsync(email with { Attachments = [fromFile with { ContentId = "bad cid" }] }, Token)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => array.SendAsync(email with { Tags = ["bad\r\ntag"] }, Token)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => array.SendAsync(email with { Metadata = new Dictionary<string, string> { ["bad key"] = "v" } }, Token)).ConfigureAwait(true);
        Assert.Throws<ArgumentException>(() => new SmtpMailTransport(new SmtpOptions("localhost", 25, false), "a@example.test", "bad\nname"));
        Assert.Throws<ArgumentException>(() => new SendGridMailTransport(client, new Secret("k"), "a@example.test", "bad\nname"));
        Assert.Throws<ArgumentException>(() => EmailAttachment.FromFile("  "));
        Assert.Throws<ArgumentNullException>(() => EmailAttachment.FromStream("a.bin", "application/octet-stream", null!));
        Assert.Throws<ArgumentException>(() => fromFile.Inline("  "));
        array.Clear();
        Assert.Empty(array.Sent);
    }

    [Fact]
    public async Task FailoverAndRoundRobinTransportsDistributeAndRecoverFromFailures()
    {
        Assert.Throws<ArgumentNullException>(() => new FailoverMailTransport(null!));
        Assert.Throws<ArgumentException>(() => new FailoverMailTransport([]));
        Assert.Throws<ArgumentNullException>(() => new FailoverMailTransport([null!]));

        var first = new FlakyTransport { Fail = true };
        var second = new ArrayMailTransport();
        var failover = new FailoverMailTransport([first, second]);
        await failover.SendAsync(new Email("u@example.test", "Hi", "Body"), Token).ConfigureAwait(true);
        Assert.Single(second.Sent);

        // Single failing transport rethrows original exception; multiple failing throws AggregateException.
        await Assert.ThrowsAsync<IOException>(() =>
            new FailoverMailTransport([new FlakyTransport { Fail = true }]).SendAsync(new Email("u@example.test", "Hi", "Body"), Token)).ConfigureAwait(true);
        var aggregate = await Assert.ThrowsAsync<AggregateException>(() =>
            new FailoverMailTransport([new FlakyTransport { Fail = true }, new FlakyTransport { Fail = true }])
                .SendAsync(new Email("u@example.test", "Hi", "Body"), Token)).ConfigureAwait(true);
        Assert.Equal(2, aggregate.InnerExceptions.Count);

        // Caller cancellation propagates immediately without trying fallback.
        using var cts = new CancellationTokenSource();
        var cancelling = new CancelTransport(cts);
        var backup = new ArrayMailTransport();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new FailoverMailTransport([cancelling, backup]).SendAsync(new Email("u@example.test", "Hi", "Body"), cts.Token)).ConfigureAwait(true);
        Assert.Empty(backup.Sent);

        // RoundRobin distributes concurrently and falls back when a node fails.
        var a = new ArrayMailTransport();
        var b = new ArrayMailTransport();
        var rr = new RoundRobinMailTransport([a, b]);
        await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(i => rr.SendAsync(new Email($"u{i}@example.test", $"S{i}", "B"), Token))).ConfigureAwait(true);
        Assert.Equal(5, a.Sent.Count);
        Assert.Equal(5, b.Sent.Count);

        var flakyA = new FlakyTransport { Fail = true };
        var healthyB = new ArrayMailTransport();
        var rrFallback = new RoundRobinMailTransport([flakyA, healthyB]);
        await rrFallback.SendAsync(new Email("x@example.test", "One", "B"), Token).ConfigureAwait(true);
        await rrFallback.SendAsync(new Email("y@example.test", "Two", "B"), Token).ConfigureAwait(true);
        Assert.Equal(2, healthyB.Sent.Count);
        healthyB.Clear();
        Assert.Empty(healthyB.Sent);

        // MailServiceProvider wires failover and roundrobin pools + global defaults from options.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Larasharp.Tests.Unit.Events.EventDeferralTests.LocalOptions(
            "MAIL_MAILER=failover\nMAIL_FAILOVER_MAILERS=broken,array\nMAIL_ROUNDROBIN_MAILERS=array,log\n"
            + "MAIL_FROM_ADDRESS=app@example.test\nMAIL_FROM_NAME=App\nMAIL_ALWAYS_TO=catchall@example.test\nMAIL_ALWAYS_REPLY_TO=reply@example.test").Settings);
        services.AddKeyedSingleton<IMailTransport>("broken", new FlakyTransport { Fail = true });
        new MailServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IMailManager>();
        await manager.SendAsync(new Email("customer@example.test", "Promo", "Body")
        {
            AdditionalTo = ["other@example.test"],
            Cc = ["cc@example.test"],
            Bcc = ["bcc@example.test"],
        }, Token).ConfigureAwait(true);
        var arrayMailer = (ArrayMailTransport)manager.Mailer("array");
        var delivered = Assert.Single(arrayMailer.Sent);
        Assert.Equal("catchall@example.test", delivered.To);
        Assert.Empty(delivered.AdditionalTo);
        Assert.Empty(delivered.Cc);
        Assert.Empty(delivered.Bcc);
        Assert.Equal("app@example.test", delivered.From);
        Assert.Equal("App", delivered.FromName);
        Assert.Equal("reply@example.test", delivered.ReplyTo);

        // RoundRobin pool also resolves cleanly via DI; unconfigured pools throw clearly.
        await manager.Mailer("roundrobin").SendAsync(new Email("rr@example.test", "RR", "Body"), Token).ConfigureAwait(true);
        Assert.Equal(2, arrayMailer.Sent.Count);

        var bareServices = new ServiceCollection();
        bareServices.AddLogging();
        bareServices.AddSingleton(Larasharp.Tests.Unit.Events.EventDeferralTests.LocalOptions("MAIL_MAILER=array").Settings);
        new MailServiceProvider().Register(bareServices);
        await using var bareProvider = bareServices.BuildServiceProvider(validateScopes: true);
        using var bareScope = bareProvider.CreateScope();
        var bareManager = bareScope.ServiceProvider.GetRequiredService<IMailManager>();
        Assert.Equal("MAIL_FAILOVER_MAILERS", Assert.Throws<InvalidOperationException>(() => bareManager.Mailer("failover")).Message);
        Assert.Equal("MAIL_ROUNDROBIN_MAILERS", Assert.Throws<InvalidOperationException>(() => bareManager.Mailer("roundrobin")).Message);
    }

    [Fact]
    public async Task MailGlobalsPendingMailMailableAndRealQueuedWorkerWorkEndToEnd()
    {
        var globals = new MailGlobals();
        Assert.Throws<ArgumentException>(() => globals.AlwaysFrom("from@example.test", "bad\nname"));
        Assert.Same(globals, globals.AlwaysFrom("from@example.test", "From Name").AlwaysReplyTo("r@example.test").AlwaysTo("dev@example.test"));
        Assert.Equal(("from@example.test", "From Name", "r@example.test", "dev@example.test"),
            (globals.DefaultFrom, globals.DefaultFromName, globals.DefaultReplyTo, globals.GlobalTo));
        var keptFrom = globals.Apply(new Email("u@example.test", "S", "B") { From = "explicit@example.test", FromName = "Explicit", ReplyTo = "exr@example.test" });
        Assert.Equal(("dev@example.test", "explicit@example.test", "Explicit", "exr@example.test"),
            (keptFrom.To, keptFrom.From, keptFrom.FromName, keptFrom.ReplyTo));
        globals.ClearAlwaysTo();
        Assert.Null(globals.GlobalTo);
        var withDefaults = globals.Apply(new Email("u@example.test", "S", "B"));
        Assert.Equal(("u@example.test", "from@example.test", "From Name", "r@example.test"),
            (withDefaults.To, withDefaults.From, withDefaults.FromName, withDefaults.ReplyTo));
        globals.Clear();
        Assert.Null(globals.DefaultFrom);

        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var driver = new FakeQueueDriver { RequeueOnRelease = true };
        var array = new ArrayMailTransport();
        var alt = new ArrayMailTransport();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Larasharp.Tests.Unit.Events.EventDeferralTests.LocalOptions("MAIL_MAILER=array").Settings);
        services.AddSingleton<IMailTransport>(array);
        services.AddKeyedSingleton<IMailTransport>("array", array);
        services.AddKeyedSingleton<IMailTransport>("alt", alt);
        services.AddSingleton(globals);
        services.AddSingleton(new MailSettings("array"));
        services.AddScoped<IMailManager, MailManager>();
        await using var intermediate = services.BuildServiceProvider();
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", driver)],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(MailFeaturesTests).Assembly),
            Atomics = new MemoryAtomicStore(clock),
            Failed = new NullFailedJobStore(),
            Time = clock,
            Services = intermediate,
        });
        services.AddSingleton(queue);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IMailManager>();

        // Fluent PendingMail direct send with multiple To, CC, BCC, ReplyTo, From, and named mailer.
        Assert.Throws<ArgumentException>(() => manager.To());
        await manager.To("plain@example.test").SendAsync(new Email("plain@example.test", "Plain", "Text"), Token).ConfigureAwait(true);
        Assert.Equal("plain@example.test", Assert.Single(array.Sent).To);
        array.Clear();

        await manager
            .To("first@example.test", "second@example.test")
            .Cc("cc@example.test")
            .Bcc("bcc@example.test")
            .ReplyTo("help@example.test")
            .From("sales@example.test", "Sales")
            .Via("alt")
            .SendAsync(new Email("third@example.test", "Offer", "Hello"), Token)
            .ConfigureAwait(true);
        var sentAlt = Assert.Single(alt.Sent);
        Assert.Equal(["first@example.test", "second@example.test", "third@example.test"], sentAlt.AllTo);
        Assert.Equal(["cc@example.test"], sentAlt.Cc);
        Assert.Equal(["bcc@example.test"], sentAlt.Bcc);
        Assert.Equal("help@example.test", sentAlt.ReplyTo);
        Assert.Equal("Sales", sentAlt.FromName);

        // Plain IMailable (default interface hooks) and Mailable send synchronously; [ShouldQueue] auto-queues directly & via PendingMail.
        await manager.SendAsync(new DirectInterfaceMailable(), Token).ConfigureAwait(true);
        await manager.To("sync@example.test").SendAsync(new WelcomeMailable("Alice"), Token).ConfigureAwait(true);
        Assert.Equal(2, array.Sent.Count);

        await manager.SendAsync(new QueuedReceiptMailable(41), Token).ConfigureAwait(true);
        await manager.To("queued@example.test").SendAsync(new QueuedReceiptMailable(42), Token).ConfigureAwait(true);
        await manager.To("queued-plain@example.test").QueueAsync(new Email("queued-plain@example.test", "QP", "B"), cancellationToken: Token).ConfigureAwait(true);
        await manager.QueueAsync(new DirectInterfaceMailable(), new DispatchOptions { Queue = "mail" }, null, Token).ConfigureAwait(true);
        await manager.SendAsync(new MinimalQueuedMailable(), Token).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => manager.QueueAsync(new NegativeBackoffMailable(), cancellationToken: Token)).ConfigureAwait(true);
        Assert.Equal(2, array.Sent.Count); // Queued mailables did not send inline.

        // Delayed LaterAsync for both Email and Mailable.
        Assert.True(await manager.To("later@example.test").LaterAsync(TimeSpan.FromSeconds(30), new Email("later@example.test", "Later", "Wait"), Token).ConfigureAwait(true));
        Assert.True(await manager.To("later2@example.test").LaterAsync(TimeSpan.FromSeconds(30), new WelcomeMailable("Bob"), Token).ConfigureAwait(true));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => manager.LaterAsync(TimeSpan.FromSeconds(-1), new Email("a@example.test", "S", "B"), null, Token)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => manager.LaterAsync(TimeSpan.FromSeconds(-1), new WelcomeMailable("Neg"), null, Token)).ConfigureAwait(true);

        // Advance clock past DelaySeconds/Delay and run worker over all 7 queued jobs.
        clock.Advance(TimeSpan.FromSeconds(45));
        var worker = new Worker(queue, new WorkerOptions { Queues = ["mail", "default"], Tries = 5 });
        for (var i = 0; i < 7; i++)
            Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Contains(alt.Sent, e => e.To == "fallback@example.test" && e.Subject == "Receipt #41");
        Assert.Contains(alt.Sent, e => e.To == "queued@example.test" && e.Subject == "Receipt #42");
        Assert.Contains(array.Sent, e => e.To == "later@example.test");
        Assert.Contains(array.Sent, e => e.To == "later2@example.test");

        // Failing queued mailable exercises SendEmailJob retry/backoff/maxExceptions/timeout/retryUntil overrides.
        var failingServices = new ServiceCollection()
            .AddSingleton<IMailTransport>(new FlakyTransport { Fail = true })
            .BuildServiceProvider();
        await using (failingServices.ConfigureAwait(true))
        {
            var retryDriver = new FakeQueueDriver { RequeueOnRelease = true };
            var retryQueue = new QueueManager(new QueueSetup
            {
                Connections = [new QueueConnection("main", retryDriver)],
                Default = "main",
                Registry = JobDiscovery.Discover(typeof(MailFeaturesTests).Assembly),
                Atomics = new MemoryAtomicStore(clock),
                Failed = new NullFailedJobStore(),
                Time = clock,
                Services = failingServices,
            });
            var job = new SendEmailJob
            {
                Email = new Email("fail@example.test", "Fail", "Body"),
                AttemptLimit = 5,
                ExceptionLimit = 2,
                AttemptTimeoutSeconds = 10,
                FailImmediatelyOnTimeout = true,
                RetryBackoffMs = [5000],
                RetryDeadline = clock.GetUtcNow().AddMinutes(10),
            };
            await retryQueue.DispatchAsync(job, Token).ConfigureAwait(true);
            var retryWorker = new Worker(retryQueue, new WorkerOptions { Tries = 5 });
            Assert.Equal(JobOutcome.Released, await retryWorker.RunNextAsync(Token).ConfigureAwait(true));
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.Equal(JobOutcome.Failed, await retryWorker.RunNextAsync(Token).ConfigureAwait(true));
        }
    }

    [Fact]
    public async Task MailFakeTracksSentQueuedOutgoingMailablesAndReset()
    {
        var services = Larasharp.Tests.Unit.Events.EventDeferralTests.CreateEventServices("MAIL_MAILER=array");
        new MailServiceProvider().Register(services);
        services.AddKeyedSingleton<IMailTransport>("alt", new ArrayMailTransport());
        var fake = MailFake.Register(services);

        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IMailManager>();

        fake.AssertNothingSent();
        fake.AssertNothingQueued();
        fake.AssertNothingOutgoing();

        await manager.To("s1@example.test", "s2@example.test").SendAsync(new WelcomeMailable("Ada"), Token).ConfigureAwait(true);
        await manager.To("q1@example.test").SendAsync(new QueuedReceiptMailable(9), Token).ConfigureAwait(true);
        await manager.To("q2@example.test").Via("smtp").QueueAsync(new WelcomeMailable("Grace"), cancellationToken: Token).ConfigureAwait(true);
        await manager.To("q3@example.test").LaterAsync(TimeSpan.FromMinutes(5), new WelcomeMailable("Linus"), Token).ConfigureAwait(true);

        fake.AssertSent(e => e.Subject == "Welcome Ada");
        fake.AssertSentTo("s2@example.test");
        fake.AssertSentCount(1);
        fake.AssertQueued(e => e.Subject == "Receipt #9");
        fake.AssertQueuedTo("q1@example.test");
        fake.AssertQueuedVia("alt", e => e.Subject == "Receipt #9");
        fake.AssertQueuedVia("smtp", e => e.Subject == "Welcome Grace");
        fake.AssertQueuedCount(3);
        fake.AssertNotQueued(e => e.Subject == "Never");
        fake.AssertOutgoingCount(4);
        Assert.Equal(TimeSpan.FromMinutes(5), fake.Queued[^1].Options.Delay);

        Assert.Throws<InvalidOperationException>(() => fake.AssertNothingQueued());
        Assert.Throws<InvalidOperationException>(() => fake.AssertNothingOutgoing());
        Assert.Throws<InvalidOperationException>(() => fake.AssertOutgoingCount(99));
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotQueued());
        Assert.Throws<InvalidOperationException>(() => fake.AssertQueuedVia("log"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertQueuedTo("nobody@example.test"));

        // Standalone MailFake works without Register().
        var standalone = new MailFake();
        Assert.Equal("fake", standalone.DefaultMailer);
        await standalone.Mailer("custom").SendAsync(new Email("c@example.test", "Custom", "Body"), Token).ConfigureAwait(true);
        standalone.AssertSentVia("custom");
        standalone.Reset();
        standalone.AssertNothingOutgoing();

        fake.Reset();
        fake.AssertNothingOutgoing();
    }

    private static void AssertInvalid(string settings, string message)
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, $"\n{settings}\n");
        Assert.Equal(message, Assert.Throws<InvalidDataException>(() => MailSettingsTests.Check(ApplicationOptions.Load(fixture.PathName))).Message);
    }

    private static async Task AssertSmtpCapturesAsync(Email email, Action<List<string>, string> assert)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var transport = new SmtpMailTransport(new SmtpOptions(endpoint.Address.ToString(), endpoint.Port, StartTls: false), "default@example.test", "Default Name");

        List<string> recipients = [];
        string data = "";
        await Task.WhenAll(
            SmtpMailTransportTests.RunSmtpSessionAsync(listener, async (reader, writer) =>
            {
                _ = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                await writer.WriteLineAsync("250 OK").ConfigureAwait(false);
                string? line;
                while ((line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false)) is not null && line != "DATA")
                {
                    recipients.Add(line);
                    await writer.WriteLineAsync("250 OK").ConfigureAwait(false);
                }
                await writer.WriteLineAsync("354 Continue").ConfigureAwait(false);
                var lines = new List<string>();
                while ((line = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false)) is not null && line != ".")
                    lines.Add(line);
                await writer.WriteLineAsync("250 OK").ConfigureAwait(false);
                data = string.Join('\n', lines);
            }, timeout.Token),
            transport.SendAsync(email, timeout.Token)).ConfigureAwait(true);
        assert(recipients, data);
    }

    private sealed class WelcomeMailable(string name) : Mailable
    {
        public override Email Build(string? defaultTo = null) =>
            new(defaultTo ?? "fallback@example.test", $"Welcome {name}", $"Hello {name}");
    }

    private sealed class DirectInterfaceMailable : IMailable
    {
        public Email Build(string? defaultTo = null) =>
            new(defaultTo ?? "direct@example.test", "Direct", "Direct body");
    }

    [ShouldQueue(AfterCommit = false)]
    private sealed class MinimalQueuedMailable : Mailable
    {
        public override Email Build(string? defaultTo = null) =>
            new(defaultTo ?? "minimal@example.test", "Minimal", "Minimal body");
    }

    [ShouldQueue(AfterCommit = false)]
    private sealed class NegativeBackoffMailable : Mailable
    {
        public override IReadOnlyList<TimeSpan> Backoff => [TimeSpan.FromSeconds(-5)];
        public override Email Build(string? defaultTo = null) =>
            new(defaultTo ?? "neg@example.test", "Neg", "Neg body");
    }

    [ShouldQueue(Queue = "mail", DelaySeconds = 10, Tries = 4, MaxExceptions = 2, TimeoutSeconds = 30, FailOnTimeout = true, AfterCommit = false)]
    private sealed class QueuedReceiptMailable(int id) : Mailable
    {
        public override string ViaMailer => "alt";
        public override IReadOnlyList<TimeSpan> Backoff => [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15)];
        public override DateTimeOffset? RetryUntil(DateTimeOffset now) => now.AddMinutes(30);
        public override Email Build(string? defaultTo = null) =>
            new(defaultTo ?? "fallback@example.test", $"Receipt #{id}", $"Total for {id}");
    }

    private sealed class FlakyTransport : IMailTransport
    {
        public bool Fail { get; set; }

        public Task SendAsync(Email email, CancellationToken cancellationToken) =>
            Fail ? Task.FromException(new IOException("transport unavailable")) : Task.CompletedTask;
    }

    private sealed class CancelTransport(CancellationTokenSource cts) : IMailTransport
    {
        public async Task SendAsync(Email email, CancellationToken cancellationToken)
        {
            await cts.CancelAsync().ConfigureAwait(false);
            cts.Token.ThrowIfCancellationRequested();
        }
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
