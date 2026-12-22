using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class BroadcastOptionsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void DefaultsToNullDriverAndSeedsConfigRepository()
    {
        using var fixture = new Fixture();
        var options = ApplicationOptions.Load(fixture.PathName);

        Assert.Equal("null", options.Broadcast.Default);
        Assert.Null(options.Broadcast.Pusher);
        Assert.Null(options.Broadcast.Redis);
        Assert.Equal("/app/{key}", options.Broadcast.WebSocket.Path);
        Assert.Equal("larasharp-key", options.Broadcast.WebSocket.Key);
        Assert.Equal(65_536, options.Broadcast.WebSocket.MaxMessageBytes);

        var config = new ConfigRepository(options);
        Assert.Equal("null", config.String("broadcasting.default"));
    }

    [Fact]
    public async Task LoadsPusherReverbRedisAndWebSocketSettingsWithSecretMasking()
    {
        using var pusherFixture = new Fixture();
        await AppendAsync(pusherFixture.PathName, """
            BROADCAST_CONNECTION=pusher
            PUSHER_APP_ID=123
            PUSHER_APP_KEY=pub-key
            PUSHER_APP_SECRET=top-secret
            PUSHER_APP_CLUSTER=eu
            BROADCAST_WEBSOCKET_PATH=/ws/{key}
            BROADCAST_WEBSOCKET_PING_INTERVAL=15
            BROADCAST_WEBSOCKET_ACTIVITY_TIMEOUT=90
            BROADCAST_WEBSOCKET_MAX_MESSAGE_BYTES=32768
            """);
        var pusherOptions = ApplicationOptions.Load(pusherFixture.PathName);
        Assert.Equal("pusher", pusherOptions.Broadcast.Default);
        Assert.NotNull(pusherOptions.Broadcast.Pusher);
        Assert.Equal("123", pusherOptions.Broadcast.Pusher.AppId);
        Assert.Equal("pub-key", pusherOptions.Broadcast.Pusher.Key);
        Assert.Equal("top-secret", pusherOptions.Broadcast.Pusher.Secret.Reveal());
        Assert.Equal("eu", pusherOptions.Broadcast.Pusher.Cluster);
        Assert.Equal(443, pusherOptions.Broadcast.Pusher.Port);
        Assert.Equal("***", pusherOptions.Display["PUSHER_APP_SECRET"]);
        Assert.Equal("/ws/{key}", pusherOptions.Broadcast.WebSocket.Path);
        Assert.Equal(TimeSpan.FromSeconds(15), pusherOptions.Broadcast.WebSocket.PingInterval);
        Assert.Equal(TimeSpan.FromSeconds(90), pusherOptions.Broadcast.WebSocket.ActivityTimeout);
        Assert.Equal(32_768, pusherOptions.Broadcast.WebSocket.MaxMessageBytes);

        using var reverbFixture = new Fixture();
        await AppendAsync(reverbFixture.PathName, """
            BROADCAST_CONNECTION=reverb
            REVERB_APP_ID=rv-1
            REVERB_APP_KEY=rv-key
            REVERB_APP_SECRET=rv-secret
            REVERB_HOST=127.0.0.1
            REVERB_PORT=9090
            REVERB_SCHEME=http
            """);
        var reverbOptions = ApplicationOptions.Load(reverbFixture.PathName);
        Assert.Equal("reverb", reverbOptions.Broadcast.Default);
        Assert.Equal("127.0.0.1", reverbOptions.Broadcast.Pusher!.Host);
        Assert.Equal(9090, reverbOptions.Broadcast.Pusher.Port);
        Assert.Equal("http", reverbOptions.Broadcast.Pusher.Scheme);
        Assert.False(reverbOptions.Broadcast.Pusher.Encrypted);
        Assert.Equal("***", reverbOptions.Display["REVERB_APP_SECRET"]);

        using var redisFixture = new Fixture();
        await AppendAsync(redisFixture.PathName, """
            BROADCAST_CONNECTION=redis
            REDIS_CONNECTION=localhost:6379
            BROADCAST_REDIS_CONNECTION=broadcast
            BROADCAST_REDIS_PREFIX=app:
            """);
        var redisOptions = ApplicationOptions.Load(redisFixture.PathName);
        Assert.Equal("redis", redisOptions.Broadcast.Default);
        Assert.NotNull(redisOptions.RedisConnection);
        Assert.Equal("broadcast", redisOptions.Broadcast.Redis!.Connection);
        Assert.Equal("app:", redisOptions.Broadcast.Redis.Prefix);
    }

    [Fact]
    public async Task RejectsInvalidBroadcastSettings()
    {
        using var badDriver = new Fixture();
        await AppendAsync(badDriver.PathName, "BROADCAST_CONNECTION=bad driver!");
        Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(badDriver.PathName));

        using var badPath = new Fixture();
        await AppendAsync(badPath.PathName, "BROADCAST_WEBSOCKET_PATH=no-leading-slash");
        Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(badPath.PathName));

        using var badHost = new Fixture();
        await AppendAsync(badHost.PathName, """
            BROADCAST_CONNECTION=pusher
            PUSHER_APP_ID=1
            PUSHER_APP_KEY=k
            PUSHER_APP_SECRET=s
            PUSHER_HOST=not a valid host!!
            """);
        Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(badHost.PathName));

        using var badMasterKey = new Fixture();
        await AppendAsync(badMasterKey.PathName, "BROADCAST_ENCRYPTION_MASTER_KEY=not-base64!");
        Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(badMasterKey.PathName));

        using var shortMasterKey = new Fixture();
        await AppendAsync(shortMasterKey.PathName, "BROADCAST_ENCRYPTION_MASTER_KEY=" + Convert.ToBase64String(new byte[16]));
        Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(shortMasterKey.PathName));
    }

    [Fact]
    public async Task EnforcesProductionWebSocketSecretAndLoadsEncryptionMasterKey()
    {
        var validMasterKey = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());

        using var prodMissing = new Fixture();
        var prodContent = (await File.ReadAllTextAsync(prodMissing.PathName, Token))
            .Replace("APP_ENV=local", "APP_ENV=production", StringComparison.Ordinal)
            .Replace("DB_PASSWORD=change-me", "DB_PASSWORD=strong-db-pass", StringComparison.Ordinal)
            .Replace("FILESYSTEM_KEY=change-me", "FILESYSTEM_KEY=" + new string('a', 64), StringComparison.Ordinal);
        FileProtection.WriteOwnerOnly(prodMissing.PathName, prodContent + "\nBROADCAST_CONNECTION=websocket\n", overwrite: true);
        var prodError = Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(prodMissing.PathName));
        Assert.Contains("BROADCAST_WEBSOCKET_SECRET", prodError.Message, StringComparison.Ordinal);

        using var prodConfigured = new Fixture();
        FileProtection.WriteOwnerOnly(
            prodConfigured.PathName,
            prodContent + $"\nBROADCAST_CONNECTION=websocket\nBROADCAST_WEBSOCKET_APP_SECRET=prod-ws-secret\nBROADCAST_ENCRYPTION_MASTER_KEY={validMasterKey}\n",
            overwrite: true);
        var loaded = ApplicationOptions.Load(prodConfigured.PathName);
        Assert.Equal("prod-ws-secret", loaded.Broadcast.WebSocket.Secret.Reveal());
        Assert.Equal("***", loaded.Display["BROADCAST_WEBSOCKET_APP_SECRET"]);
        Assert.Equal(validMasterKey, loaded.Broadcast.EncryptionMasterKey!.Reveal());
        Assert.Equal("***", loaded.Display["BROADCAST_ENCRYPTION_MASTER_KEY"]);
    }

    private static Task AppendAsync(string path, string lines) =>
        File.AppendAllTextAsync(path, "\n" + lines + "\n", Token);
}
