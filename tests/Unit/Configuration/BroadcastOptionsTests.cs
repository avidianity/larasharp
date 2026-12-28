using Larasharp.Framework.Redis;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class BroadcastOptionsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void DefaultsToNullDriverAndSkipsUnselectedDriverSettings()
    {
        using var fixture = new Fixture();
        var options = ApplicationOptions.Load(fixture.PathName);
        var broadcast = options.Settings.Get<BroadcastOptions>();
        var pusher = options.Settings.Get<PusherBroadcastSettings>();
        var redis = options.Settings.Get<RedisBroadcastOptions>();

        Assert.Equal("null", broadcast.Default);
        Assert.Null(pusher.Pusher);
        Assert.Null(pusher.Reverb);
        Assert.Equal("default", redis.Connection);
        Assert.Equal("", redis.Prefix);
        Assert.Equal("/app/{key}", broadcast.WebSocket.Path);
        Assert.Equal("larasharp-key", broadcast.WebSocket.Key);
        Assert.Equal(TimeSpan.FromSeconds(30), broadcast.WebSocket.PingInterval);
        Assert.Equal(65_536, broadcast.WebSocket.MaxMessageBytes);

        using var services = BuildServices(options);
        broadcast.Check(services);
        pusher.Check(services);
        redis.Check(services);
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
        var pusherBroadcast = pusherOptions.Settings.Get<BroadcastOptions>();
        var pusherSettings = pusherOptions.Settings.Get<PusherBroadcastSettings>();
        Assert.Equal("pusher", pusherBroadcast.Default);
        Assert.NotNull(pusherSettings.Pusher);
        Assert.Equal("123", pusherSettings.Pusher.AppId);
        Assert.Equal("pub-key", pusherSettings.Pusher.Key);
        Assert.Equal("top-secret", pusherSettings.Pusher.Secret.Reveal());
        Assert.Equal("eu", pusherSettings.Pusher.Cluster);
        Assert.Equal(443, pusherSettings.Pusher.Port);
        Assert.Equal("***", pusherOptions.Display["PUSHER_APP_SECRET"]);
        Assert.Equal("/ws/{key}", pusherBroadcast.WebSocket.Path);
        Assert.Equal(TimeSpan.FromSeconds(15), pusherBroadcast.WebSocket.PingInterval);
        Assert.Equal(TimeSpan.FromSeconds(90), pusherBroadcast.WebSocket.ActivityTimeout);
        Assert.Equal(32_768, pusherBroadcast.WebSocket.MaxMessageBytes);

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
        var reverbBroadcast = reverbOptions.Settings.Get<BroadcastOptions>();
        var reverbSettings = reverbOptions.Settings.Get<PusherBroadcastSettings>();
        Assert.Equal("reverb", reverbBroadcast.Default);
        Assert.Equal("127.0.0.1", reverbSettings.Reverb!.Host);
        Assert.Equal(9090, reverbSettings.Reverb.Port);
        Assert.Equal("http", reverbSettings.Reverb.Scheme);
        Assert.Equal("***", reverbOptions.Display["REVERB_APP_SECRET"]);

        using var redisFixture = new Fixture();
        await AppendAsync(redisFixture.PathName, """
            BROADCAST_CONNECTION=redis
            REDIS_CONNECTION=localhost:6379
            BROADCAST_REDIS_CONNECTION=broadcast
            BROADCAST_REDIS_PREFIX=app:
            """);
        var redisOptions = ApplicationOptions.Load(redisFixture.PathName);
        var redisBroadcast = redisOptions.Settings.Get<BroadcastOptions>();
        var redisSettings = redisOptions.Settings.Get<RedisBroadcastOptions>();
        Assert.Equal("redis", redisBroadcast.Default);
        Assert.NotNull(redisOptions.Settings.Get<RedisOptions>().Connection);
        Assert.Equal("broadcast", redisSettings.Connection);
        Assert.Equal("app:", redisSettings.Prefix);
    }

    [Fact]
    public async Task RejectsInvalidBroadcastSettings()
    {
        using var badDriver = new Fixture();
        await AppendAsync(badDriver.PathName, "BROADCAST_CONNECTION=bad driver!");
        Assert.Equal("BROADCAST_CONNECTION must be a valid driver name.",
            (await Assert.ThrowsAsync<InvalidDataException>(() => CheckBroadcastAsync(ApplicationOptions.Load(badDriver.PathName)))).Message);

        using var badPath = new Fixture();
        await AppendAsync(badPath.PathName, "BROADCAST_WEBSOCKET_PATH=no-leading-slash");
        Assert.Equal("BROADCAST_WEBSOCKET_PATH must start with '/'.",
            (await Assert.ThrowsAsync<InvalidDataException>(() => CheckBroadcastAsync(ApplicationOptions.Load(badPath.PathName)))).Message);

        using var badHost = new Fixture();
        await AppendAsync(badHost.PathName, """
            BROADCAST_CONNECTION=pusher
            PUSHER_APP_ID=1
            PUSHER_APP_KEY=k
            PUSHER_APP_SECRET=s
            PUSHER_HOST=not a valid host!!
            """);
        Assert.Equal("PUSHER_HOST must be a host name or an IP address.",
            Assert.Throws<InvalidDataException>(() => CheckPusher(ApplicationOptions.Load(badHost.PathName))).Message);

        using var unselectedBadHost = new Fixture();
        await AppendAsync(unselectedBadHost.PathName, """
            BROADCAST_CONNECTION=null
            PUSHER_APP_ID=1
            PUSHER_APP_KEY=k
            PUSHER_APP_SECRET=s
            PUSHER_HOST=not a valid host!!
            """);
        Assert.Equal("PUSHER_HOST must be a host name or an IP address.",
            Assert.Throws<InvalidDataException>(() => CheckPusher(ApplicationOptions.Load(unselectedBadHost.PathName))).Message);

        using var badMasterKey = new Fixture();
        await AppendAsync(badMasterKey.PathName, "BROADCAST_ENCRYPTION_MASTER_KEY=not-base64!");
        Assert.Equal("BROADCAST_ENCRYPTION_MASTER_KEY must be a base64-encoded 32-byte key.",
            (await Assert.ThrowsAsync<InvalidDataException>(() => CheckBroadcastAsync(ApplicationOptions.Load(badMasterKey.PathName)))).Message);

        using var shortMasterKey = new Fixture();
        await AppendAsync(shortMasterKey.PathName, "BROADCAST_ENCRYPTION_MASTER_KEY=" + Convert.ToBase64String(new byte[16]));
        Assert.Equal("BROADCAST_ENCRYPTION_MASTER_KEY must be a base64-encoded 32-byte key.",
            (await Assert.ThrowsAsync<InvalidDataException>(() => CheckBroadcastAsync(ApplicationOptions.Load(shortMasterKey.PathName)))).Message);

        using var missingRedis = new Fixture();
        await AppendAsync(missingRedis.PathName, "BROADCAST_CONNECTION=redis");
        Assert.Equal("REDIS_CONNECTION is required.",
            Assert.Throws<InvalidDataException>(() => CheckRedis(ApplicationOptions.Load(missingRedis.PathName))).Message);
    }

    [Fact]
    public async Task UnselectedPusherOrReverbSettingsDoNotDemandCredentialsButStillValidatePresentValues()
    {
        using var pusherPartial = new Fixture();
        await AppendAsync(pusherPartial.PathName, """
            BROADCAST_CONNECTION=null
            PUSHER_APP_CLUSTER=mt1
            PUSHER_PORT=443
            PUSHER_SCHEME=https
            """);
        CheckPusher(ApplicationOptions.Load(pusherPartial.PathName));

        using var reverbPartial = new Fixture();
        await AppendAsync(reverbPartial.PathName, """
            BROADCAST_CONNECTION=null
            REVERB_HOST=localhost
            """);
        var reverbOptions = ApplicationOptions.Load(reverbPartial.PathName);
        Assert.Equal(8080, reverbOptions.Settings.Get<PusherBroadcastSettings>().Reverb!.Port);
        CheckPusher(reverbOptions);

        using var pusherSelectedWithIncompleteReverb = new Fixture();
        await AppendAsync(pusherSelectedWithIncompleteReverb.PathName, """
            BROADCAST_CONNECTION=pusher
            PUSHER_APP_ID=1
            PUSHER_APP_KEY=k
            PUSHER_APP_SECRET=s
            REVERB_HOST=localhost
            """);
        CheckPusher(ApplicationOptions.Load(pusherSelectedWithIncompleteReverb.PathName));

        using var unselectedInvalidPort = new Fixture();
        await AppendAsync(unselectedInvalidPort.PathName, """
            BROADCAST_CONNECTION=null
            PUSHER_PORT=99999
            """);
        Assert.Equal("PUSHER_PORT must be between 1 and 65535.",
            Assert.Throws<InvalidDataException>(() => CheckPusher(ApplicationOptions.Load(unselectedInvalidPort.PathName))).Message);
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
        var prodError = await Assert.ThrowsAsync<InvalidDataException>(() => CheckBroadcastAsync(ApplicationOptions.Load(prodMissing.PathName)));
        Assert.Contains("BROADCAST_WEBSOCKET_SECRET", prodError.Message, StringComparison.Ordinal);

        using var prodMissingKey = new Fixture();
        FileProtection.WriteOwnerOnly(
            prodMissingKey.PathName,
            prodContent + "\nBROADCAST_CONNECTION=websocket\nBROADCAST_WEBSOCKET_SECRET=prod-ws-secret\n",
            overwrite: true);
        var missingKeyError = await Assert.ThrowsAsync<InvalidDataException>(() => CheckBroadcastAsync(ApplicationOptions.Load(prodMissingKey.PathName)));
        Assert.Contains("BROADCAST_WEBSOCKET_KEY", missingKeyError.Message, StringComparison.Ordinal);

        using var prodConfigured = new Fixture();
        FileProtection.WriteOwnerOnly(
            prodConfigured.PathName,
            prodContent + $"\nBROADCAST_CONNECTION=websocket\nBROADCAST_WEBSOCKET_KEY=prod-ws-key\nBROADCAST_WEBSOCKET_APP_SECRET=prod-ws-secret\nBROADCAST_ENCRYPTION_MASTER_KEY={validMasterKey}\n",
            overwrite: true);
        var loaded = ApplicationOptions.Load(prodConfigured.PathName);
        var broadcast = loaded.Settings.Get<BroadcastOptions>();
        await CheckBroadcastAsync(loaded);
        Assert.Equal("prod-ws-secret", broadcast.WebSocket.Secret.Reveal());
        Assert.Equal("***", loaded.Display["BROADCAST_WEBSOCKET_APP_SECRET"]);
        Assert.Equal(validMasterKey, broadcast.EncryptionMasterKey!.Reveal());
        Assert.Equal("***", loaded.Display["BROADCAST_ENCRYPTION_MASTER_KEY"]);
    }

    private static async Task CheckBroadcastAsync(ApplicationOptions options)
    {
        var services = BuildServices(options);
        await using (services.ConfigureAwait(false))
            options.Settings.Get<BroadcastOptions>().Check(services);
    }

    private static void CheckPusher(ApplicationOptions options)
    {
        using var services = BuildServices(options);
        options.Settings.Get<PusherBroadcastSettings>().Check(services);
    }

    private static void CheckRedis(ApplicationOptions options)
    {
        using var services = BuildServices(options);
        options.Settings.Get<RedisBroadcastOptions>().Check(services);
    }

    private static ServiceProvider BuildServices(ApplicationOptions options)
    {
        var services = new ServiceCollection();
        new ConfigurationServiceProvider(options).Register(services);
        new BroadcastingServiceProvider().Register(services);
        new PusherBroadcastingServiceProvider().Register(services);
        new RedisBroadcastingServiceProvider().Register(services);
        return services.BuildServiceProvider();
    }

    private static Task AppendAsync(string path, string lines) =>
        File.AppendAllTextAsync(path, "\n" + lines + "\n", Token);
}
