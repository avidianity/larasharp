using Larasharp.App.Bootstrap;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

/// <summary>Verifies <c>config:show</c> masking and validation branches for D3 package settings.</summary>
public sealed class SettingsMaskingTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ConfigShowHidesAllSecretsForLoggingTelemetryBroadcastingAndNotifications()
    {
        var masterKey = Convert.ToBase64String(Enumerable.Range(1, 32).Select(static i => (byte)i).ToArray());
        string[] secrets = ["slack-secret-token", "otel-pass", "ws-secret-value", masterKey, "pusher-secret-value", "reverb-secret-value"];
        string[] lines =
        [
            "LOG_SLACK_WEBHOOK_URL=https://hooks.slack.com/services/T000/B000/slack-secret-token",
            "OTEL_ENABLED=false",
            "OTEL_EXPORTER_OTLP_ENDPOINT=https://otel-user:otel-pass@collector.example.test",
            "BROADCAST_CONNECTION=pusher",
            "BROADCAST_WEBSOCKET_SECRET=ws-secret-value",
            $"BROADCAST_ENCRYPTION_MASTER_KEY={masterKey}",
            "PUSHER_APP_ID=app-1",
            "PUSHER_APP_KEY=pub-key",
            "PUSHER_APP_SECRET=pusher-secret-value",
            "REVERB_APP_ID=rev-1",
            "REVERB_APP_KEY=rev-key",
            "REVERB_APP_SECRET=reverb-secret-value",
            "NOTIFICATION_TRANSPORT=log",
        ];
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\n" + string.Join('\n', lines) + "\n", Token);

        var kernel = Application.Configure().CreateConsole(fixture.Root);
        foreach (var section in (string[])["logging", "telemetry", "broadcasting", "notifications"])
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(0, await kernel.RunAsync(["config:show", section], output, error, input: null, Token));
            var text = output.ToString();
            foreach (var secret in secrets)
                Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void BroadcastOptionsRejectsOutOfRangeWebSocketSettingsAndMissingDriver()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        Assert.Equal("BROADCAST_CONNECTION is required.",
            Assert.Throws<InvalidDataException>(() => new BroadcastOptions("").Check(services)).Message);

        var valid = new BroadcastOptions("null");
        Assert.Equal("BROADCAST_WEBSOCKET_PING_INTERVAL must be between 1 and 3600.",
            Assert.Throws<InvalidDataException>(() => (valid with { WebSocket = valid.WebSocket with { PingInterval = TimeSpan.Zero } }).Check(services)).Message);
        Assert.Equal("BROADCAST_WEBSOCKET_ACTIVITY_TIMEOUT must be between 1 and 86400.",
            Assert.Throws<InvalidDataException>(() => (valid with { WebSocket = valid.WebSocket with { ActivityTimeout = TimeSpan.Zero } }).Check(services)).Message);
        Assert.Equal("BROADCAST_WEBSOCKET_MAX_MESSAGE_BYTES must be between 1 and 10485760.",
            Assert.Throws<InvalidDataException>(() => (valid with { WebSocket = valid.WebSocket with { MaxMessageBytes = 0 } }).Check(services)).Message);
        Assert.Equal("BROADCAST_WEBSOCKET_MAX_CHANNELS must be between 1 and 10000.",
            Assert.Throws<InvalidDataException>(() => (valid with { WebSocket = valid.WebSocket with { MaxChannelsPerConnection = 0 } }).Check(services)).Message);
        Assert.Equal("BROADCAST_WEBSOCKET_MAX_PRESENCE_MEMBERS must be between 0 and 1000000.",
            Assert.Throws<InvalidDataException>(() => (valid with { WebSocket = valid.WebSocket with { MaxPresenceMembers = -1 } }).Check(services)).Message);
    }

    [Fact]
    public void PusherBroadcastSettingsChecksMissingAndInvalidFieldsForPusherAndReverb()
    {
        using var pusherServices = new ServiceCollection().AddSingleton(new BroadcastOptions("pusher")).BuildServiceProvider();
        Assert.Equal("PUSHER_APP_ID is required.",
            Assert.Throws<InvalidDataException>(() => new PusherBroadcastSettings().Check(pusherServices)).Message);
        Assert.Equal("PUSHER_APP_KEY is required.",
            Assert.Throws<InvalidDataException>(() => new PusherBroadcastSettings(Pusher: new("1", "", new Secret("s"))).Check(pusherServices)).Message);
        Assert.Equal("PUSHER_APP_SECRET is required.",
            Assert.Throws<InvalidDataException>(() => new PusherBroadcastSettings(Pusher: new("1", "k", new Secret(""))).Check(pusherServices)).Message);
        Assert.Equal("PUSHER_SCHEME must be http or https.",
            Assert.Throws<InvalidDataException>(() => new PusherBroadcastSettings(Pusher: new("1", "k", new Secret("s"), Scheme: "ftp")).Check(pusherServices)).Message);
        Assert.Equal("PUSHER_PORT must be between 1 and 65535.",
            Assert.Throws<InvalidDataException>(() => new PusherBroadcastSettings(Pusher: new("1", "k", new Secret("s"), Port: 0)).Check(pusherServices)).Message);

        using var reverbServices = new ServiceCollection().AddSingleton(new BroadcastOptions("reverb")).BuildServiceProvider();
        Assert.Equal("REVERB_APP_ID is required.",
            Assert.Throws<InvalidDataException>(() => new PusherBroadcastSettings().Check(reverbServices)).Message);
    }

    [Fact]
    public void EnvKeysFiltersByPrefixAndSuffix()
    {
        var env = new Env(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["LOG_DAILY_LEVEL"] = "info",
            ["LOG__LEVEL"] = "debug",
            ["LOG_LEVEL"] = "warning",
            ["OTHER_KEY"] = "x",
        });

        Assert.Equal(["LOG_DAILY_LEVEL"], env.Keys("LOG_", "_LEVEL").OrderBy(static key => key, StringComparer.Ordinal).ToArray());
        Assert.Throws<ArgumentException>(() => env.Keys(" "));
        Assert.Throws<ArgumentNullException>(() => env.Keys("LOG_", null!));
    }
}
