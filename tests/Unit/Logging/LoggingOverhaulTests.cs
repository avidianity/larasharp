using Larasharp.Framework.Configuration;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Tests.Support.Core;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Logging;

public sealed class LoggingOverhaulTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task CustomDiChannelWorksWithoutBeingInLogChannelOrLogStackAndHonorsOptionalLevel() =>
        RunWithDriversAsync(
            "LOG_CHANNEL=daily\nLOG_STACK=daily\nLOG_LEVEL=info\nLOG_AUDIT_LEVEL=error",
            "audit",
            "metrics",
            async (log, audit, metrics) =>
            {
                // "audit" honors LOG_AUDIT_LEVEL=error even though absent from LOG_CHANNEL and LOG_STACK.
                await log.Channel("audit").InfoAsync("audit.ignored", Token).ConfigureAwait(true);
                await log.Channel("audit").ErrorAsync("audit.recorded", Token).ConfigureAwait(true);
                Assert.Equal("audit.recorded", Assert.Single(audit.Entries).EventName);

                // "metrics" inherits LOG_LEVEL=info without any LOG_METRICS_LEVEL setting.
                await log.Channel("metrics").DebugAsync("metrics.ignored", Token).ConfigureAwait(true);
                await log.Channel("metrics").InfoAsync("metrics.recorded", Token).ConfigureAwait(true);
                Assert.Equal("metrics.recorded", Assert.Single(metrics.Entries).EventName);

                Assert.Throws<ArgumentException>("name", () => log.Channel(" "));
                Assert.Throws<ArgumentOutOfRangeException>("name", () => log.Channel("unregistered"));
            });

    [Fact]
    public async Task BootSkipsInactiveStackDriversWhenChannelIsNotStack()
    {
        using var fixture = new Fixture();
        var resolvedInactive = false;
        using var host = ChannelTests.Build(
            fixture,
            "LOG_CHANNEL=daily\nLOG_STACK=daily,slack,inactive_custom",
            services => services.AddKeyedSingleton<ILogDriver>("inactive_custom", (_, _) =>
            {
                resolvedInactive = true;
                throw new InvalidOperationException("inactive driver must not resolve");
            }));

        await host.StartAsync(Token);
        Assert.False(resolvedInactive);
        await host.StopAsync(Token);

        // When LOG_CHANNEL=stack, missing stack drivers still fail at startup.
        using var activeFixture = new Fixture();
        using var activeHost = ChannelTests.Build(activeFixture, "LOG_CHANNEL=stack\nLOG_STACK=daily,unregistered_member");
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => activeHost.StartAsync(Token));
        Assert.Equal("LOG_STACK names a driver that no installed package registers. Registered: daily, null, opentelemetry, otel, single, slack, stack, stderr, stdout.", error.Message);
    }

    [Fact]
    public Task AdHocStackAndSeverityShorthandsAndWithoutContextWorkEndToEnd() =>
        RunWithDriversAsync(
            "LOG_CHANNEL=null\nLOG_LEVEL=debug\nLOG_ALERTS_LEVEL=warning",
            "primary",
            "alerts",
            async (log, primary, alerts) =>
            {
                log.ShareContext("tenant", "acme");

                var adHoc = log.Stack("primary", "alerts");
                adHoc.WithContext("step", "one");
                adHoc.WithContext("temp", "drop-me");
                adHoc.WithoutContext("temp");

                await adHoc.EmergencyAsync("ev.emergency", Token).ConfigureAwait(true);
                await adHoc.AlertAsync("ev.alert", Token).ConfigureAwait(true);
                await adHoc.CriticalAsync("ev.critical", Token).ConfigureAwait(true);
                await adHoc.ErrorAsync("ev.error", Token).ConfigureAwait(true);
                await adHoc.WarningAsync("ev.warning", Token).ConfigureAwait(true);
                await adHoc.NoticeAsync("ev.notice", Token).ConfigureAwait(true);
                await adHoc.InfoAsync("ev.info", Token).ConfigureAwait(true);
                await adHoc.DebugAsync("ev.debug", Token).ConfigureAwait(true);

                Assert.Equal(8, primary.Entries.Count);
                Assert.Equal(
                    [Severity.Emergency, Severity.Alert, Severity.Critical, Severity.Error, Severity.Warning, Severity.Notice, Severity.Info, Severity.Debug],
                    primary.Entries.Select(entry => entry.Level));
                Assert.Equal(5, alerts.Entries.Count);

                var parsed = JsonNode.Parse(primary.Entries[0].Json)!.AsObject();
                Assert.Equal("Emergency", parsed["Level"]!.GetValue<string>());
                Assert.Equal("ev.emergency", parsed["Event"]!.GetValue<string>());
                Assert.Equal("acme", parsed["Shared"]!["tenant"]!.GetValue<string>());
                Assert.Equal("one", parsed["Context"]!["step"]!.GetValue<string>());
                Assert.False(parsed["Context"]!.AsObject().ContainsKey("temp"));

                Assert.Throws<ArgumentException>("channels", () => log.Stack());
                Assert.Throws<ArgumentException>("channels", () => log.Stack("primary", "primary"));
                Assert.Throws<ArgumentException>("channels", () => log.Stack("stack"));
                Assert.Throws<ArgumentOutOfRangeException>("channels", () => log.Stack("primary", "unknown"));
            });

    private static async Task RunWithDriversAsync(
        string settings,
        string firstName,
        string secondName,
        Func<Log, ChannelTests.Recorder, ChannelTests.Recorder, Task> body)
    {
        using var fixture = new Fixture();
        var first = new ChannelTests.Recorder();
        var second = new ChannelTests.Recorder();
        using var host = ChannelTests.Build(fixture, settings, services =>
        {
            services.AddKeyedSingleton<ILogDriver>(firstName, first);
            services.AddKeyedSingleton<ILogDriver>(secondName, second);
        });
        await host.StartAsync(Token).ConfigureAwait(false);
        using var scope = host.Services.CreateScope();
        await body(scope.ServiceProvider.GetRequiredService<Log>(), first, second).ConfigureAwait(false);
        await host.StopAsync(Token).ConfigureAwait(false);
    }
}
