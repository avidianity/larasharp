using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Mail.Contracts;
using Larasharp.Framework.Mail.Transports;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Mail;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Hosting;
using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Logging;

public sealed class ChannelTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private const string Webhook = "https://hooks.slack.com/services/team/channel/example";

    [Theory]
    [InlineData("LOG_STACK=daily,stack", "LOG_STACK must be a list of distinct channel names without 'stack'.")]
    [InlineData("LOG_STACK=daily,daily", "LOG_STACK must be a list of distinct channel names without 'stack'.")]
    [InlineData("LOG_CHANNEL=slack", "LOG_SLACK_WEBHOOK_URL is required.")]
    [InlineData("LOG_SLACK_WEBHOOK_URL=https://example.test/services/a/b/c", "LOG_SLACK_WEBHOOK_URL must be a valid Slack incoming webhook URL.")]
    public void InvalidSettingsFailBeforeDelivery(string settings, string expected)
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, "\n" + settings);
        using var services = new ServiceCollection().BuildServiceProvider();
        Assert.Equal(expected, Assert.Throws<InvalidDataException>(() =>
            ApplicationOptions.Load(fixture.PathName).Settings.Get<LogOptions>().Check(services)).Message);
    }

    [Theory]
    [InlineData("smtp", typeof(SmtpMailTransport))]
    [InlineData("sendgrid", typeof(SendGridMailTransport))]
    public async Task SelectsConfiguredMailerWithoutSending(string name, Type expected)
    {
        using var fixture = new Fixture();
        var settings = $"MAIL_MAILER={name}\nMAIL_FROM_ADDRESS=sender@example.test\nMAIL_HOST=localhost\n" +
            "MAIL_USERNAME=example\nMAIL_PASSWORD=private\nSENDGRID_API_KEY=private";
        using var host = Build(fixture, settings);
        await host.StartAsync(Token);
        var options = host.Services.GetRequiredService<ApplicationOptions>();
        Assert.Equal("***", options.Display["SENDGRID_API_KEY"]);
        Assert.Equal("***", options.Display["MAIL_PASSWORD"]);
        Assert.True(host.Services.GetRequiredService<MailSettings>().Smtp.StartTls);
        Assert.Equal(587, host.Services.GetRequiredService<MailSettings>().Smtp.Port);
        Assert.IsType(expected, host.Services.GetRequiredService<IMailTransport>());
        Assert.False(host.Services.GetRequiredKeyedService<SocketsHttpHandler>("sendgrid").AllowAutoRedirect);
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task StackHonorsDriverThresholdsAndLogsOnlyMailMetadata()
    {
        using var fixture = new Fixture();
        using var handler = new Capture();
        using var client = new HttpClient(handler);
        var custom = new Recorder();
        using var host = BuildStack(fixture, $"LOG_STACK=probe,slack\nLOG_SLACK_LEVEL=error\nLOG_SLACK_WEBHOOK_URL={Webhook}", client, custom);
        await host.StartAsync(Token);
        Assert.Equal("***", host.Services.GetRequiredService<ApplicationOptions>().Display["LOG_SLACK_WEBHOOK_URL"]);
        var mail = host.Services.GetRequiredService<IMailTransport>();
        await mail.SendAsync(new Email("private@example.test", "private subject", "private content"), Token);
        var recorded = Assert.Single(custom.Entries);
        Assert.Equal("mail.logged", recorded.EventName);
        Assert.DoesNotContain("private", recorded.Json, StringComparison.Ordinal);
        Assert.Empty(handler.Messages);
        using var scope = host.Services.CreateScope();
        var log = scope.ServiceProvider.GetRequiredService<Log>();
        log.WithContext("api_key", "private");
        await log.WriteAsync(Severity.Error, "example.failed", Token);
        Assert.Equal("[Error] example.failed", Assert.Single(handler.Messages));
        Assert.DoesNotContain("private", custom.Entries.Last().Json, StringComparison.Ordinal);
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task EntryNamesTheVersionOfTheApplicationAndNotOfTheFramework()
    {
        using var fixture = new Fixture();
        using var handler = new Capture();
        using var client = new HttpClient(handler);
        var custom = new Recorder();
        using var host = BuildStack(fixture, "LOG_STACK=probe", client, custom);
        await host.StartAsync(Token);
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<Log>().InfoAsync("example.written", Token);
        var version = typeof(ChannelTests).Assembly.GetName().Version!.ToString(3);
        Assert.NotEqual(typeof(Log).Assembly.GetName().Version!.ToString(3), version);
        Assert.Equal(version, JsonNode.Parse(custom.Entries.Last().Json)!["Build"]!.GetValue<string>());
        await host.StopAsync(Token);
    }

    [Fact]
    public async Task StackAttemptsOtherDriversWhenSlackFails()
    {
        using var fixture = new Fixture();
        using var handler = new Capture { Fail = true };
        using var client = new HttpClient(handler);
        var custom = new Recorder();
        using var host = BuildStack(fixture, $"LOG_STACK=slack,probe\nLOG_SLACK_WEBHOOK_URL={Webhook}", client, custom);
        using var scope = host.Services.CreateScope();
        var log = scope.ServiceProvider.GetRequiredService<Log>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => log.WriteAsync(Severity.Error, "failed", Token));
        Assert.DoesNotContain(Webhook, error.ToString(), StringComparison.Ordinal);
        Assert.Single(custom.Entries);
    }

    [Fact]
    public async Task MailKeepsCorrelationOnlyInTheCallingScope()
    {
        using var fixture = new Fixture();
        var recorder = new Recorder();
        using var host = Build(fixture, "LOG_STACK=probe", services => services.AddKeyedSingleton<ILogDriver>("probe", recorder));
        var mail = host.Services.GetRequiredService<IMailTransport>();
        var email = new Email("private@example.test", "private subject", "private body");
        using var scope = host.Services.CreateScope();
        await FrameworkProviders.BindAsync(scope.ServiceProvider, () =>
        {
            scope.ServiceProvider.GetRequiredService<Log>().ShareContext("operation", "import");
            return mail.SendAsync(email, Token);
        });
        await mail.SendAsync(email, Token);
        Assert.Contains("import", recorder.Entries[0].Json, StringComparison.Ordinal);
        Assert.DoesNotContain("import", recorder.Entries[1].Json, StringComparison.Ordinal);
        Assert.All(recorder.Entries, entry => Assert.DoesNotContain("private", entry.Json, StringComparison.Ordinal));
    }

    [Fact]
    public void ResolvesBuiltInDriversAndRejectsMissingDeliverySettings()
    {
        using var fixture = new Fixture();
        using var host = Build(fixture, "LOG_STACK=stdout,stderr,otel,opentelemetry");
        foreach (var channel in host.Services.GetRequiredService<LogOptions>().Stack)
            Assert.Same(host.Services.GetRequiredKeyedService<ILogDriver>(channel),
                host.Services.GetRequiredKeyedService<ILogDriver>(channel));
        Assert.Equal("LOG_SLACK_WEBHOOK_URL", Assert.Throws<InvalidOperationException>(() =>
            host.Services.GetRequiredKeyedService<ILogDriver>("slack")).Message);
        Assert.Equal("MAIL_HOST", Assert.Throws<InvalidOperationException>(() =>
            host.Services.GetRequiredKeyedService<IMailTransport>("smtp")).Message);
        Assert.Equal("SENDGRID_API_KEY", Assert.Throws<InvalidOperationException>(() =>
            host.Services.GetRequiredKeyedService<IMailTransport>("sendgrid")).Message);
    }

    [Fact]
    public async Task StackAllowsMemberChannelMoreVerboseThanGlobalLevel()
    {
        using var fixture = new Fixture();
        using var handler = new Capture();
        using var client = new HttpClient(handler);
        var custom = new Recorder();
        using var host = BuildStack(fixture,
            $"LOG_LEVEL=info\nLOG_STACK=probe,slack\nLOG_PROBE_LEVEL=debug\nLOG_SLACK_LEVEL=error\nLOG_SLACK_WEBHOOK_URL={Webhook}",
            client, custom);
        using var scope = host.Services.CreateScope();
        var log = scope.ServiceProvider.GetRequiredService<Log>();
        await log.WriteAsync(Severity.Debug, "verbose.event", Token);
        Assert.Equal("verbose.event", Assert.Single(custom.Entries).EventName);
        Assert.Empty(handler.Messages);
        await log.WriteAsync(Severity.Error, "critical.event", Token);
        Assert.Equal(2, custom.Entries.Count);
        Assert.Equal("[Error] critical.event", Assert.Single(handler.Messages));
    }

    [Fact]
    public async Task ExplicitStackLevelGatesStackMembers()
    {
        using var fixture = new Fixture();
        var custom = new Recorder();
        using var host = Build(fixture,
            "LOG_LEVEL=info\nLOG_STACK=probe\nLOG_PROBE_LEVEL=debug\nLOG_STACK_LEVEL=error",
            services => services.AddKeyedSingleton<ILogDriver>("probe", custom));
        using var scope = host.Services.CreateScope();
        var log = scope.ServiceProvider.GetRequiredService<Log>();
        await log.WriteAsync(Severity.Debug, "filtered.debug", Token);
        await log.WriteAsync(Severity.Warning, "filtered.warning", Token);
        await log.WriteAsync(Severity.Error, "allowed.error", Token);
        Assert.Equal("allowed.error", Assert.Single(custom.Entries).EventName);
    }

    [Fact]
    public async Task SlackDriverHandlesRejectedResponsesTimeoutAndCallerCancellation()
    {
        using var nonOkStatus = new Capture { Status = HttpStatusCode.InternalServerError, ResponseBody = "ok" };
        var statusError = await AssertSlackErrorAsync<InvalidOperationException>(nonOkStatus, "bad.status", Token);
        Assert.Contains("500", statusError.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Webhook, statusError.ToString(), StringComparison.Ordinal);

        using var badBody = new Capture { Status = HttpStatusCode.OK, ResponseBody = "invalid_payload" };
        var bodyError = await AssertSlackErrorAsync<InvalidOperationException>(badBody, "bad.body", Token);
        Assert.Contains("200", bodyError.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Webhook, bodyError.ToString(), StringComparison.Ordinal);

        using var timeoutHandler = new Capture { Timeout = true };
        var timeoutError = await AssertSlackErrorAsync<InvalidOperationException>(timeoutHandler, "timed.out", Token);
        Assert.Equal("Slack delivery failed.", timeoutError.Message);

        using var source = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var cancelHandler = new Capture { CancelSource = source };
        await AssertSlackErrorAsync<OperationCanceledException>(cancelHandler, "cancelled", source.Token);
    }

    private static IHost BuildStack(Fixture fixture, string settings, HttpClient client, Recorder custom) =>
        Build(fixture, settings, services =>
        {
            services.AddKeyedSingleton("slack", client);
            services.AddKeyedSingleton<ILogDriver>("probe", custom);
        });

    private static async Task<TException> AssertSlackErrorAsync<TException>(
        Capture handler, string eventName, CancellationToken token)
        where TException : Exception
    {
        using var fixture = new Fixture();
        using var client = new HttpClient(handler);
        using var host = Build(fixture, $"LOG_CHANNEL=slack\nLOG_SLACK_WEBHOOK_URL={Webhook}",
            services => services.AddKeyedSingleton("slack", client));
        using var scope = host.Services.CreateScope();
        return await Assert.ThrowsAnyAsync<TException>(() =>
            scope.ServiceProvider.GetRequiredService<Log>().WriteAsync(Severity.Error, eventName, token)).ConfigureAwait(false);
    }

    internal static IHost Build(Fixture fixture, string settings, Action<IServiceCollection>? customize = null)
    {
        File.AppendAllText(fixture.PathName, "\n" + settings);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = fixture.Root });
        FrameworkProviders.Register(builder.Services, ApplicationOptions.Load(fixture.PathName), Application.Configure(), []);
        customize?.Invoke(builder.Services);
        return builder.Build();
    }

    internal sealed class Recorder : ILogDriver
    {
        internal List<LogEntry> Entries { get; } = [];

        public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class Capture : HttpMessageHandler
    {
        internal bool Fail { get; init; }
        internal bool Timeout { get; init; }
        internal CancellationTokenSource? CancelSource { get; init; }
        internal HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        internal string ResponseBody { get; init; } = "ok";
        internal List<string> Messages { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(Webhook, request.RequestUri!.AbsoluteUri);
            Assert.Equal(HttpMethod.Post, request.Method);
            if (Fail)
                throw new HttpRequestException(Webhook);
            if (Timeout)
                throw new TaskCanceledException("Simulated timeout.");
            if (CancelSource is not null)
            {
                await CancelSource.CancelAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            var content = await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Messages.Add(JsonNode.Parse(content)!["text"]!.GetValue<string>());
            return new HttpResponseMessage(Status) { Content = new StringContent(ResponseBody) };
        }
    }
}
