"""The C# file that proves broadcasting in the program that verify_aot.py publishes."""

BROADCAST_SMOKE = r"""using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Drivers;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Framework.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

/// <summary>Uses the drivers, the authorization endpoint, the socket server and the Redis backplane.</summary>
internal static class BroadcastSmoke
{
    private const string SavedJson = "{\"id\":7,\"name\":\"Ann\",\"paid\":true,\"note\":null}";
    private static readonly string MasterKey = Convert.ToBase64String(new byte[32]);

    internal static async Task RunAsync(TimeProvider clock)
    {
        await PusherAsync(clock);
        await ServerAsync();
    }

    private static async Task PusherAsync(TimeProvider clock)
    {
        using var handler = new PusherStub();
        using var client = new HttpClient(handler);
        IBroadcastDriver pusher = new PusherBroadcastDriver(
            client, new PusherBroadcastOptions("1", "key", new Secret("secret")), clock, "pusher", new Secret(MasterKey));
        var payload = new Dictionary<string, object?> { ["id"] = 7, ["name"] = "Ann", ["paid"] = true, ["note"] = null };
        var message = BroadcastMessage.Prepare(["private-encrypted-orders", "orders"], "saved", payload, new BroadcastEncrypter(new Secret(MasterKey)));
        await pusher.BroadcastAsync(message);
        var sharedSecret = (await pusher.AuthorizeAsync("private-encrypted-orders", "1.2")).SharedSecret!;
        var data = handler.Bodies.Select(static body => JsonElement.Parse(body).GetProperty("data").GetString()!).ToArray();
        Check(data.Length == 2 && data[1] == SavedJson && data[0] != SavedJson, "Pusher sent the wrong data");
        Check(BroadcastEncrypter.Decrypt(sharedSecret, data[0]) == SavedJson, "Pusher encryption failed");

        var published = new List<string>();
        var redis = new RedisStub();
        await redis.SubscribeAsync("", (_, text) =>
        {
            published.Add(JsonElement.Parse(text).GetProperty("data").GetRawText());
            return Task.CompletedTask;
        });
        await new RedisBroadcastDriver(redis).BroadcastAsync(message);
        Check(published.SequenceEqual(data), "The Redis driver sent other data than Pusher");
    }

    private static async Task ServerAsync()
    {
        var redis = new RedisStub();
        await using var app = await StartAsync(redis);
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        var secret = (await AuthorizeAsync(http, "private-encrypted-orders", "1.2")).GetProperty("shared_secret").GetString()!;
        var events = new List<BroadcastBackplaneMessage>();
        await using var subscription = await new RedisBroadcastBackplane(redis).SubscribeAsync(message =>
        {
            events.Add(message);
            return Task.CompletedTask;
        });

        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri($"ws://{http.BaseAddress.Authority}/app/smoke"), CancellationToken.None);
        var established = await ReceiveAsync(socket, "pusher:connection_established");
        var auth = await AuthorizeAsync(http, "presence-chat", established.GetProperty("socket_id").GetString()!);
        var subscribe = $"{{\"event\":\"pusher:subscribe\",\"data\":{{\"channel\":\"presence-chat\",\"auth\":{Quote(auth, "auth")},\"channel_data\":{Quote(auth, "channel_data")}}}}}";
        await socket.SendAsync(Encoding.UTF8.GetBytes(subscribe), WebSocketMessageType.Text, true, CancellationToken.None);
        var presence = (await ReceiveAsync(socket, "pusher_internal:subscription_succeeded")).GetProperty("presence");
        Check(presence.GetProperty("hash").GetProperty("7").GetProperty("name").GetString() == "Ann", "Presence failed");

        // No code reads these properties, so trimming removes them unless the framework keeps them.
        await app.Services.GetRequiredService<IBroadcaster>().BroadcastEventAsync(new SmokeSaved(7, "Ann") { Tags = [1, 2] });
        const string eventJson = "{\"Id\":7,\"Name\":\"Ann\",\"Tags\":[1,2]}";
        var saved = events.Where(static message => message.EventName == "SmokeSaved").ToArray();
        Check(saved.Length == 2, $"The backplane received {saved.Length} events instead of 2");
        Check(saved[1].DataJson == eventJson, "Trimming changed the event: " + saved[1].DataJson);
        Check(BroadcastEncrypter.Decrypt(secret, saved[0].DataJson) == eventJson, "The encrypted event is wrong");
        await app.StopAsync();
    }

    private static async Task<WebApplication> StartAsync(RedisStub redis)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(ApplicationOptions.FromEnvironment(Settings())).AddSingleton<IRedisConnection>(redis);
        IServiceProviderModule[] providers =
        [
            new RedisBroadcastingServiceProvider(),
            new EncryptionBroadcastingServiceProvider(),
            new BroadcastingServiceProvider(static channels =>
            {
                channels.Channel("orders", static (_, _) => true);
                channels.Channel("chat", static (_, _, _) => Task.FromResult<object?>(new Dictionary<string, object?> { ["name"] = "Ann" }));
            }),
        ];
        foreach (var provider in providers)
            provider.Register(builder.Services);

        var app = builder.Build();
        app.UseWebSockets();
        app.Use(static (context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "7")], "Smoke"));
            return next(context);
        });
        app.MapBroadcastingAuth();
        app.MapBroadcastingWebSockets();
        foreach (var provider in providers)
            await provider.BootAsync(app.Services, CancellationToken.None);
        await app.StartAsync();
        return app;
    }

    private static Dictionary<string, string> Settings() => new()
    {
        ["APP_NAME"] = "smoke", ["APP_ENV"] = "testing", ["DB_CONNECTION"] = "sqlite", ["DB_DATABASE"] = ":memory:",
        ["QUEUE_CONNECTION"] = "sync", ["CACHE_STORE"] = "array", ["FILESYSTEM_DISK"] = "array", ["FILESYSTEM_KEY"] = new string('a', 64),
        ["FILESYSTEM_URL"] = "https://files.example.test/", ["LOG_CHANNEL"] = "null", ["LOG_STACK"] = "null", ["LOG_LEVEL"] = "info",
        ["LOG_DAILY_DAYS"] = "7", ["MAIL_MAILER"] = "log", ["RATE_LIMIT_PER_MINUTE"] = "60", ["OTEL_ENABLED"] = "false",
        ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://localhost:4317", ["REDIS_CONNECTION"] = "localhost",
        ["BROADCAST_CONNECTION"] = "websocket", ["BROADCAST_WEBSOCKET_KEY"] = "smoke", ["BROADCAST_WEBSOCKET_SECRET"] = "smoke-secret",
        ["BROADCAST_ENCRYPTION_MASTER_KEY"] = MasterKey,
    };

    private static async Task<JsonElement> AuthorizeAsync(HttpClient http, string channel, string socketId)
    {
        using var form = new FormUrlEncodedContent([new("channel_name", channel), new("socket_id", socketId)]);
        using var response = await http.PostAsync(new Uri("/broadcasting/auth", UriKind.Relative), form);
        Check(response.IsSuccessStatusCode, $"Authorization of {channel} answered {(int)response.StatusCode}");
        return JsonElement.Parse(await response.Content.ReadAsStringAsync());
    }

    private static async Task<JsonElement> ReceiveAsync(ClientWebSocket socket, string eventName)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var buffer = new byte[16_384];
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, timeout.Token);
            var frame = JsonElement.Parse(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (frame.GetProperty("event").GetString() == eventName)
                return JsonElement.Parse(frame.GetProperty("data").GetString()!);
        }
    }

    private static string Quote(JsonElement element, string property) => element.GetProperty(property).GetRawText();

    private static void Check(bool ok, string message)
    {
        if (!ok)
            throw new InvalidOperationException(message);
    }
}

internal sealed record SmokeSaved(int Id, string Name) : IShouldBroadcast
{
    public int[] Tags { get; init; } = [];

    public IReadOnlyList<Channel> BroadcastOn() => [new EncryptedPrivateChannel("orders"), new Channel("orders")];
}

internal sealed class PusherStub : HttpMessageHandler
{
    internal List<string> Bodies { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
    }
}

internal sealed class RedisStub : IRedisConnection
{
    private readonly List<Func<string, string, Task>> handlers = [];

    public string Name => "smoke";
    public string KeyPrefix => "";
    public IDatabase Database => throw new NotSupportedException();

    public async Task<long> PublishAsync(string channel, string message)
    {
        foreach (var handler in handlers.ToArray())
            await handler(channel, message);
        return handlers.Count;
    }

    public Task<IAsyncDisposable> SubscribeAsync(string channel, Func<string, string, Task> handler)
    {
        handlers.Add(handler);
        return Task.FromResult<IAsyncDisposable>(new MemoryStream());
    }

    public Task<TimeSpan> PingAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    public Task<string?> GetAsync(string key) => throw new NotSupportedException();
    public Task<T?> GetJsonAsync<T>(string key, JsonSerializerOptions? options) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<string, string?>> MGetAsync(IEnumerable<string> keys) => throw new NotSupportedException();
    public Task<bool> SetAsync(string key, string value, TimeSpan? expiry, bool onlyIfAbsent) => throw new NotSupportedException();
    public Task<bool> SetJsonAsync<T>(string key, T value, TimeSpan? expiry, bool onlyIfAbsent, JsonSerializerOptions? options) => throw new NotSupportedException();
    public Task<bool> MSetAsync(IReadOnlyDictionary<string, string> values, bool onlyIfAbsent) => throw new NotSupportedException();
    public Task<bool> DeleteAsync(string key) => throw new NotSupportedException();
    public Task<long> DeleteManyAsync(IEnumerable<string> keys) => throw new NotSupportedException();
    public Task<bool> ExistsAsync(string key) => throw new NotSupportedException();
    public Task<bool> ExpireAsync(string key, TimeSpan expiry) => throw new NotSupportedException();
    public Task<bool> PersistAsync(string key) => throw new NotSupportedException();
    public Task<TimeSpan?> TimeToLiveAsync(string key) => throw new NotSupportedException();
    public Task<long> IncrementAsync(string key, long amount) => throw new NotSupportedException();
    public Task<long> DecrementAsync(string key, long amount) => throw new NotSupportedException();
    public Task<bool> HashSetAsync(string key, string field, string value) => throw new NotSupportedException();
    public Task<string?> HashGetAsync(string key, string field) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<string, string>> HashGetAllAsync(string key) => throw new NotSupportedException();
    public Task<bool> HashDeleteAsync(string key, string field) => throw new NotSupportedException();
    public Task<long> ListPushLeftAsync(string key, string value) => throw new NotSupportedException();
    public Task<long> ListPushRightAsync(string key, string value) => throw new NotSupportedException();
    public Task<string?> ListPopLeftAsync(string key) => throw new NotSupportedException();
    public Task<string?> ListPopRightAsync(string key) => throw new NotSupportedException();
    public Task<IReadOnlyList<string>> ListRangeAsync(string key, long startIndex, long endIndex) => throw new NotSupportedException();
    public Task<bool> SetAddAsync(string key, string member) => throw new NotSupportedException();
    public Task<bool> SetRemoveAsync(string key, string member) => throw new NotSupportedException();
    public Task<bool> SetContainsAsync(string key, string member) => throw new NotSupportedException();
    public Task<IReadOnlyList<string>> SetMembersAsync(string key) => throw new NotSupportedException();
    public Task<IAsyncDisposable> SubscribeAsync(IEnumerable<string> channels, Func<string, string, Task> handler) => throw new NotSupportedException();
    public Task<IAsyncDisposable> PatternSubscribeAsync(string pattern, Func<string, string, Task> handler) => throw new NotSupportedException();
    public Task<IAsyncDisposable> PatternSubscribeAsync(IEnumerable<string> patterns, Func<string, string, Task> handler) => throw new NotSupportedException();
    public Task<RedisResult> EvaluateAsync(string script, IReadOnlyList<string> keys, IReadOnlyList<RedisValue> values) => throw new NotSupportedException();
    public Task<RedisResult> EvaluateShaAsync(string sha1, IReadOnlyList<string> keys, IReadOnlyList<RedisValue> values) => throw new NotSupportedException();
    public void Pipeline(Action<IBatch> build) => throw new NotSupportedException();
    public Task<bool> TransactionAsync(Action<ITransaction> build) => throw new NotSupportedException();
    public IAsyncEnumerable<string> ScanAsync(string pattern, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();
    public RedisThrottle Throttle(string key) => throw new NotSupportedException();
    public RedisFunnel Funnel(string key) => throw new NotSupportedException();
}
"""
