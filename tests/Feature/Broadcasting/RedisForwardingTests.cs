using System.Collections.Concurrent;
using System.Globalization;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Core;
using Microsoft.AspNetCore.Hosting;
using Xunit;

namespace Larasharp.Tests.Feature.Broadcasting;

/// <summary>Proves that the real client reads what the <c>redis</c> driver publishes when a server only forwards it.</summary>
public sealed class RedisForwardingTests
{
    private const string Marker = "sécure 秘密 🔐";
    private static readonly string[] Channels = ["orders", "private-orders", "private-encrypted-orders"];
    private static readonly Dictionary<string, object?> Payload = new() { ["secret"] = Marker, ["amount"] = 42 };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RealClientDecryptsWhatTheRedisDriverPublished()
    {
        EchoScript.RequirePrerequisites();
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(
            fixture.PathName,
            $"\nBROADCAST_CONNECTION=redis\nREDIS_CONNECTION=localhost\nBROADCAST_ENCRYPTION_MASTER_KEY={Convert.ToBase64String(new byte[32])}\n",
            Token);
        var redis = new FakeRedisConnection();
        await using var app = BuildHost(ApplicationOptions.Load(fixture.PathName), redis);
        await app.StartAsync(Token);

        var port = new Uri(app.Urls.Single()).Port.ToString(CultureInfo.InvariantCulture);
        var (exitCode, stdout, stderr) = await EchoScript.RunAsync(
            "redis-forward.mjs", [port, JsonSerializer.Serialize(Payload)], TimeSpan.FromSeconds(30), Token);

        Assert.True(exitCode == 0, $"Exit code {exitCode}.\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
        var published = redis.Published.ToDictionary(static item => item.Channel, static item => JsonElement.Parse(item.Message).GetProperty("data"));
        Assert.Equal(Channels.Order(StringComparer.Ordinal), published.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["nonce", "ciphertext"], published["private-encrypted-orders"].EnumerateObject().Select(static property => property.Name));
        Assert.Equal(Marker, published["private-orders"].GetProperty("secret").GetString());
        await app.StopAsync(Token);
    }

    private static WebApplication BuildHost(ApplicationOptions options, FakeRedisConnection redis)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(options).AddSingleton<IRedisConnection>(redis);
        var registry = new ProviderRegistry();
        registry.Register(builder.Services, new BroadcastingServiceProvider(static channels => channels.Channel("orders", static (_, _) => true)));
        registry.Register(builder.Services, new EncryptionBroadcastingServiceProvider());
        registry.Register(builder.Services, new RedisBroadcastingServiceProvider());
        registry.Attach(builder.Services);

        var app = builder.Build();
        app.UseWebSockets();
        app.Use(static (context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "7")], "Test"));
            return next(context);
        });
        app.MapBroadcastingAuth();
        app.MapPost("/test/broadcast", static async (IBroadcaster broadcaster) =>
        {
            await broadcaster.BroadcastAsync(Channels, "saved", Payload).ConfigureAwait(false);
            return Results.Ok();
        });
        app.Map("/app/{key}", (Func<HttpContext, Task>)(context => ServeClientAsync(context, redis)));
        return app;
    }

    /// <summary>The small server of an application: it knows the Pusher protocol, and nothing about encryption.</summary>
    private static async Task ServeClientAsync(HttpContext context, FakeRedisConnection redis)
    {
        using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        var subscriptions = new ConcurrentBag<IAsyncDisposable>();
        await SendAsync("""{"event":"pusher:connection_established","data":"{\"socket_id\":\"1.2\",\"activity_timeout\":120}"}""").ConfigureAwait(false);
        var buffer = new byte[8192];
        while (await socket.ReceiveAsync(buffer, context.RequestAborted).ConfigureAwait(false) is { MessageType: WebSocketMessageType.Text } result)
        {
            var frame = JsonElement.Parse(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (frame.GetProperty("event").GetString() != "pusher:subscribe")
                continue;
            var name = frame.GetProperty("data").GetProperty("channel").GetString()!;
            subscriptions.Add(await redis.SubscribeAsync(name, ForwardAsync).ConfigureAwait(false));
            await SendAsync($$"""{"event":"pusher_internal:subscription_succeeded","channel":"{{name}}","data":"{}"}""").ConfigureAwait(false);
        }

        foreach (var subscription in subscriptions)
            await subscription.DisposeAsync().ConfigureAwait(false);

        Task ForwardAsync(string channel, string message)
        {
            var published = JsonElement.Parse(message);
            return SendAsync($$"""{"event":{{published.GetProperty("event").GetRawText()}},"channel":"{{channel}}","data":{{published.GetProperty("data").GetRawText()}}}""");
        }

        Task SendAsync(string text) => socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, context.RequestAborted);
    }
}
