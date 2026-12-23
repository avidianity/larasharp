# Broadcasting

Larasharp provides real-time event broadcasting across Pusher, Reverb, Redis pub/sub, and a built-in ASP.NET Core Pusher-protocol WebSocket server.
Events remain decoupled from broadcasting through `IEventDispatchInterceptor`, keeping `Larasharp.Events` free of broadcasting dependencies.

## Configuration

Set `BROADCAST_CONNECTION` in `.env` to choose the default broadcast driver.
The default value is `null`, which discards broadcasts safely when real-time delivery is disabled.

Supported built-in drivers:
- `null` - discards broadcasts without network activity.
- `log` - records broadcast events through `IStructuredLog` or `ILogger`.
- `array` - captures broadcasts in memory for local development and tests.
- `pusher` - delivers events via Pusher's HTTP REST API with HMAC-SHA256 request and channel signing.
- `reverb` - uses the Pusher protocol targeting a self-hosted Reverb server.
- `websocket` - delivers directly through the built-in Pusher-protocol WebSocket server hub.
- `redis` - publishes JSON envelopes to Redis pub/sub channels (provided by `Larasharp.Broadcasting.Redis`).

Environment variables:

```env
BROADCAST_CONNECTION=websocket
BROADCAST_WEBSOCKET_PATH=/app/{key}
BROADCAST_WEBSOCKET_KEY=larasharp-key
BROADCAST_WEBSOCKET_SECRET=replace-with-a-random-secret
BROADCAST_ENCRYPTION_MASTER_KEY=base64-encoded-32-byte-master-key
```

In `production`, `BROADCAST_WEBSOCKET_SECRET` is required when `BROADCAST_CONNECTION=websocket` (unless inherited from Pusher or Reverb settings).
Local and testing environments fall back to a development default when unset.

Set `BROADCAST_ENCRYPTION_MASTER_KEY` to a base64-encoded 32-byte key whenever you authorize or broadcast on `private-encrypted-*` channels.
Larasharp derives a 32-byte per-channel `shared_secret` from `BROADCAST_ENCRYPTION_MASTER_KEY` using HKDF-SHA256 (never from the app secret) and encrypts each event payload with AES-256-GCM bound to the channel name as associated data in a `{"nonce":"<base64>","ciphertext":"<base64>"}` JSON envelope.
Authorizing or broadcasting to an `EncryptedPrivateChannel` fails with an `InvalidOperationException` when `BROADCAST_ENCRYPTION_MASTER_KEY` is not configured.

For Pusher or Reverb:

```env
BROADCAST_CONNECTION=pusher
PUSHER_APP_ID=123456
PUSHER_APP_KEY=your-app-key
PUSHER_APP_SECRET=your-app-secret
PUSHER_APP_CLUSTER=mt1
```

For Redis pub/sub or multi-node WebSocket scaling:

```env
BROADCAST_CONNECTION=redis
REDIS_CONNECTION=localhost:6379
BROADCAST_REDIS_CONNECTION=default
BROADCAST_REDIS_PREFIX=larasharp:
```

## Defining Broadcastable Events

Implement `IShouldBroadcast` on any domain event to broadcast it automatically when dispatched through `IEventDispatcher`.

```csharp
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;

public sealed record OrderShipped(Guid OrderId, string TrackingCode) : IShouldBroadcast
{
    public IReadOnlyList<Channel> BroadcastOn() => [new PrivateChannel($"orders.{OrderId}")];
    public string BroadcastAs() => "order.shipped";
    public bool DontBroadcastToCurrentUser() => true;
}
```

By default, broadcasting runs asynchronously on the queue via `BroadcastEventJob`.
Apply `[BroadcastNow]` to bypass the queue and deliver immediately.
Apply `[AfterCommit]` to defer broadcasting until the active `AmbientTransaction` commits.
Override `BroadcastWhen()` to suppress broadcasting conditionally, `BroadcastWith()` to customize the payload dictionary, `BroadcastConnection()` to target a named driver, and `BroadcastQueue()` to route the queued job to a specific queue.

## Channels and Authorization

Four channel types are provided:
- `Channel("news")` - public channel requiring no authorization.
- `PrivateChannel("orders.42")` - emits `private-orders.42` and requires authorization.
- `EncryptedPrivateChannel("orders.42")` - emits `private-encrypted-orders.42`, derives a per-channel `shared_secret` from `BROADCAST_ENCRYPTION_MASTER_KEY`, and encrypts event payloads with AES-256-GCM.
- `PresenceChannel("chat.lobby")` - emits `presence-chat.lobby` and tracks active members.

Register channel authorization patterns in `routes/Channels.cs` using `{param}` wildcards.

```csharp
using System.Security.Claims;
using Larasharp.Framework.Broadcasting.Contracts;

namespace Larasharp.App.Routes;

internal static class Channels
{
    internal static void Register(IBroadcastChannelRegistry channels)
    {
        channels.Channel("orders.{orderId}", (user, parameters) =>
            user.FindFirstValue(ClaimTypes.NameIdentifier) == parameters["orderId"]);

        channels.Channel("chat.{room}", (user, _, _) => Task.FromResult<object?>(new Dictionary<string, object?>
        {
            ["id"] = user.FindFirstValue(ClaimTypes.NameIdentifier),
            ["name"] = user.Identity?.Name,
        }));
    }
}
```

You can also scaffold a typed `IBroadcastChannel` handler with the CLI generator:

```sh
dotnet run --project app -- make:channel Orders OrderUpdates
```

Register typed handlers with `channels.Channel<OrderUpdatesChannel>("orders.{orderId}")`.

## Opt-In HTTP and WebSocket Endpoints

Larasharp registers zero broadcasting HTTP routes by default.
Opt in explicitly when enabling browser or Echo clients.
Import `Larasharp.Framework.Broadcasting.Server` in both files.

Add the middleware to `Application.ConfigureMiddleware` in `bootstrap/Application.cs`:

```csharp
using Larasharp.Framework.Broadcasting.Server;

internal static void ConfigureMiddleware(IApplicationBuilder pipeline)
{
    pipeline.UseWebSockets();
    pipeline.UseBroadcastingSocketId();
}
```

Map the endpoints in `routes/ApiRoutes.cs`:

```csharp
using Larasharp.Framework.Broadcasting.Server;

internal static void Map(WebApplication app)
{
    app.MapControllers();
    app.MapBroadcastingAuth();
    app.MapBroadcastingWebSockets();
}
```

`UseBroadcastingSocketId()` captures the incoming `X-Socket-ID` request header into the ambient `IBroadcaster` scope so events returning `DontBroadcastToCurrentUser() => true` exclude the sender.
`MapBroadcastingAuth()` exposes `POST /broadcasting/auth` accepting both `application/x-www-form-urlencoded` and `application/json` under standard rate limiting, validating socket IDs (`^\d+\.\d+$`) and channel names.
`MapBroadcastingWebSockets()` exposes the built-in Pusher-protocol WebSocket server at `BROADCAST_WEBSOCKET_PATH` (default `/app/{key}`).

The built-in WebSocket hub supports `pusher:connection_established`, `pusher:ping`/`pusher:pong`, `pusher:subscribe`/`pusher:unsubscribe`, HMAC signature verification for private and presence channels, `pusher_internal:member_added`/`pusher_internal:member_removed`, client whisper events (`client-*`) on authorized private and presence channels, `socket_id` exclusion, `MaxMessageBytes` enforcement, `MaxChannelsPerConnection` (`BROADCAST_WEBSOCKET_MAX_CHANNELS`, default `100`) enforcement, and idle connection timeout checks with server-initiated `pusher:ping` frames.
When Redis is configured, `RedisBroadcastingServiceProvider` registers `RedisBroadcastBackplane` automatically and subscribes lazily on the first WebSocket hub connection so channel events, client whispers, and presence `pusher_internal:member_added`/`pusher_internal:member_removed` notifications fan out across multiple server nodes without opening idle Redis pub/sub subscriptions.
Because `IBroadcastBackplane` is a stateless pub/sub transport without shared presence storage, the initial presence `here` member snapshot in `pusher_internal:subscription_succeeded` reflects members connected to the local node.

## Testing with BroadcastFake

Replace `IBroadcaster` and `IBroadcastDriver` in tests with `BroadcastFake`:

```csharp
var fake = BroadcastFake.Register(services);
await broadcaster.BroadcastEventAsync(new OrderShipped(orderId, "TRK-1"));

fake.AssertSent<OrderShipped>();
fake.AssertSentOn($"private-orders.{orderId}");
fake.AssertSentTimes("order.shipped", 1);
```

## Telemetry

`Larasharp.Broadcasting` emits standard `System.Diagnostics` spans and metrics under the `Larasharp.Broadcasting` source and meter:
- Span: `broadcast <event>` with tags `broadcast.driver`, `broadcast.event`, and `broadcast.channels.count`.
- Metrics: `broadcast.events`, `broadcast.errors`, `broadcast.duration` (ms), and `broadcast.connections`.
