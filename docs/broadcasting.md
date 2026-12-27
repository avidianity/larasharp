# Broadcasting

Larasharp provides real-time event broadcasting across Pusher, Reverb, Redis pub/sub, and a built-in ASP.NET Core Pusher-protocol WebSocket server.
Events remain decoupled from broadcasting through `IEventDispatchInterceptor`, keeping `Larasharp.Events` free of broadcasting dependencies.
Channels are separate for each tenant of [`Larasharp.Tenancy`](tenancy.md#broadcasting).

## Configuration

Set `BROADCAST_CONNECTION` in `.env` to choose the default broadcast driver.
The default value is `null`, which discards broadcasts safely when real-time delivery is disabled.

Supported drivers:
- `null` - discards broadcasts without network activity.
- `log` - records broadcast events through `IStructuredLog` or `ILogger`.
- `array` - captures broadcasts in memory for local development and tests.
- `pusher` - delivers events via Pusher's HTTP REST API with HMAC-SHA256 request and channel signing (provided by `Larasharp.Broadcasting.Pusher`).
- `reverb` - uses the Pusher protocol targeting a self-hosted Reverb server (provided by `Larasharp.Broadcasting.Pusher`).
- `websocket` - delivers directly through the built-in Pusher-protocol WebSocket server hub.
- `redis` - publishes JSON envelopes to Redis pub/sub channels for a WebSocket server of your own (provided by `Larasharp.Broadcasting.Redis`).
  Laravel Echo cannot read these channels, and the built-in WebSocket server does not deliver them.

`Larasharp.Framework` already contains the driver packages and the encryption package.
An application that references `Larasharp.Broadcasting` on its own adds the packages it uses and registers their providers:

| Package | Provider | Use it for |
| --- | --- | --- |
| `Larasharp.Broadcasting.Pusher` | `PusherBroadcastingServiceProvider` | `pusher`, `reverb`; it also registers the encryption provider |
| `Larasharp.Broadcasting.Encryption` | `EncryptionBroadcastingServiceProvider` | `private-encrypted-*` channels on every other driver |
| `Larasharp.Broadcasting.Redis` | `RedisBroadcastingServiceProvider` | `redis`, and events between several WebSocket servers |

Without its package, a driver fails with an error that names the package.
The second form is for a connection that an event selects with `BroadcastConnection()`:

```text
BROADCAST_CONNECTION=pusher needs the package Larasharp.Broadcasting.Pusher.
Broadcast connection 'pusher' needs the package Larasharp.Broadcasting.Pusher.
```

Environment variables:

```env
BROADCAST_CONNECTION=websocket
BROADCAST_WEBSOCKET_PATH=/app/{key}
BROADCAST_WEBSOCKET_KEY=larasharp-key
BROADCAST_WEBSOCKET_SECRET=replace-with-a-random-secret
BROADCAST_ENCRYPTION_MASTER_KEY=base64-encoded-32-byte-master-key
```

Outside `local` and `testing` environments, `BROADCAST_WEBSOCKET_SECRET` and `BROADCAST_WEBSOCKET_KEY` are required whenever `BROADCAST_CONNECTION=websocket` or `MapBroadcastingWebSockets()` is mapped.
Local and testing environments fall back to development defaults when unset.

> Breaking change: `BROADCAST_WEBSOCKET_KEY` and `BROADCAST_WEBSOCKET_SECRET` no longer fall back to `REVERB_*` or `PUSHER_*`.
> Outside `local` and `testing` environments, set both variables whenever `BROADCAST_CONNECTION=websocket` or `MapBroadcastingWebSockets()` is mapped.

> Breaking change: `broadcasting.*` keys are no longer seeded into `IConfigRepository`.
> Inject `BroadcastOptions`, `PusherBroadcastSettings`, or `RedisBroadcastOptions` instead, and customize them with `SettingsStore.Change<T>`.

Set `BROADCAST_ENCRYPTION_MASTER_KEY` to a base64-encoded 32-byte key whenever you authorize or broadcast on `private-encrypted-*` channels.
Larasharp derives a 32-byte per-channel `shared_secret` as `SHA-256(UTF8(channel_name) || raw_master_key)` (never from the app secret), matching the official Pusher server libraries.
Each encrypted event payload is sealed with NaCl secretbox (XSalsa20-Poly1305, 24-byte random nonce, 16-byte authentication tag prepended to the ciphertext) in a `{"nonce":"<base64>","ciphertext":"<base64>"}` JSON envelope.
Authorizing or broadcasting to an `EncryptedPrivateChannel` fails with an `InvalidOperationException` when `BROADCAST_ENCRYPTION_MASTER_KEY` is not configured.

Broadcasting to a `private-encrypted-*` channel also needs the package `Larasharp.Broadcasting.Encryption`.
Without it, the broadcast fails before any channel, queue, log or Redis server receives the event:

```text
Channel 'private-encrypted-orders.42' needs the package Larasharp.Broadcasting.Encryption.
```

The event fails for all its channels, even when only one of them is encrypted.
Queued events keep the plain payload in your queue until delivery, and failed jobs keep it until you delete them.
Use `[BroadcastNow]` when the payload must not be stored in the queue.
Every driver that sends data, also `redis` and [your own](#your-own-driver), receives the data of encrypted channels already encrypted.
The `null`, `log` and `array` drivers send nothing, so they need the package but no master key.
`BroadcastWebSocketHub.BroadcastAsync` refuses encrypted channels, so send their events through `IBroadcaster`.

> Breaking change: `BroadcastSecretBox` and the encryption of payloads moved to `Larasharp.Broadcasting.Encryption`, and `PusherBroadcastDriver` moved to `Larasharp.Broadcasting.Pusher`.
> The format on the wire did not change.

> Breaking change: `private-encrypted-*` channels now use Pusher-compatible SHA-256 shared-secret derivation and NaCl secretbox (XSalsa20-Poly1305 with a 24-byte nonce) instead of HKDF-SHA256 and AES-256-GCM.
> Any custom non-Echo consumer that previously decrypted Larasharp's AES-256-GCM format must migrate to NaCl secretbox (`tweetnacl` / `libsodium`).

For Pusher or Reverb:

```env
BROADCAST_CONNECTION=pusher
PUSHER_APP_ID=123456
PUSHER_APP_KEY=your-app-key
PUSHER_APP_SECRET=your-app-secret
PUSHER_APP_CLUSTER=mt1
```

To run the built-in WebSocket server on several servers, keep `BROADCAST_CONNECTION=websocket` and add Redis.
The servers then pass events to each other through Redis, so a client gets an event from any server:

```env
BROADCAST_CONNECTION=websocket
REDIS_CONNECTION=localhost:6379
BROADCAST_REDIS_CONNECTION=default
BROADCAST_REDIS_PREFIX=larasharp:
```

Installations with an [`APP_INSTANCE`](scaling.md#several-installations-of-one-application) append it to this prefix, so each one delivers only its own events.

Set `BROADCAST_CONNECTION=redis` only when a WebSocket server of your own subscribes to the Redis channels.
The driver publishes one message to each channel.
The Redis channel is the prefix, then the instance, then the tenant, then the name that clients use.
This is the event of the tenant `acme` with `BROADCAST_REDIS_PREFIX=larasharp:` and `APP_INSTANCE=eu`:

```text
larasharp:eu:iso:YWNtZQ:orders.42                    {"event":"order.shipped","data":{"id":42},"socket":"12.34"}
larasharp:eu:iso:YWNtZQ:private-encrypted-orders.42  {"event":"order.shipped","data":{"nonce":"<base64>","ciphertext":"<base64>"},"socket":"12.34"}
```

- Without `APP_INSTANCE`, the part `eu:` is missing.
- Without a tenant, the part `iso:YWNtZQ:` is missing.
  `YWNtZQ` is the tenant ID in base64url without padding, and `IsolationKey.Scope("orders.42", "acme")` returns `iso:YWNtZQ:orders.42`.

Your server must know the tenant of each client, for example from the hostname of its connection.
For a client of `acme` that subscribes to `orders.42`, subscribe to the complete Redis channel of `acme`.
Remove the prefix, the instance and the tenant part before you send the channel name, because the client knows only `orders.42`.
Deliver the message only to clients of that tenant.

> Warning: a server that ignores the tenant part sends the events of one tenant to the clients of another tenant.

Send `event`, `data` and the plain channel name to the subscribers, except to the socket in `socket`.
Send `data` unchanged: Laravel Echo and pusher-js decrypt it with the `shared_secret` from `/broadcasting/auth`.
This driver returns an empty `auth` value, so your server cannot verify a subscription with it.
Your server must check itself who may subscribe to private and presence channels.

> Breaking change: the `redis` driver publishes encrypted `data` on `private-encrypted-*` channels.
> A server that read the plain payload of these channels must now forward it unchanged, or decrypt it with `BroadcastEncrypter.Decrypt`.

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
- `EncryptedPrivateChannel("orders.42")` - emits `private-encrypted-orders.42`, derives a per-channel `shared_secret` from `BROADCAST_ENCRYPTION_MASTER_KEY`, and encrypts event payloads with NaCl secretbox (XSalsa20-Poly1305).
- `PresenceChannel("chat.lobby")` - emits `presence-chat.lobby` and tracks active members.

The prefixes `private-`, `private-encrypted-` and `presence-` are lowercase.
A name such as `Private-orders.42`, or a prefixed name with a space around it, throws an `ArgumentException` instead of becoming a public channel.
The channel types check the complete name, so `new PrivateChannel("x ")` and `new PrivateChannel("Encrypted-x")` throw too.
Characters outside ASCII in front of a prefix or inside it are refused too, because nobody can see some of them:

```text
Channel '<U+200B>private-x' is not a valid 'private-' channel. Start the name with the prefix in lowercase, without spaces around the name.
```

Control characters are refused in every name.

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

With [`Larasharp.Tenancy`](tenancy.md#broadcasting), call `UseTenancy` between these two lines, or the server does not start.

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
`MapBroadcastingAuth()` exposes `POST /broadcasting/auth` accepting both `application/x-www-form-urlencoded` and `application/json` under standard rate limiting, validating socket IDs (`^\d+\.\d+$`) and channel names, and rejecting presence `channel_data` that cannot fit inside `MaxMessageBytes` with HTTP `413`.
`MapBroadcastingWebSockets()` exposes the built-in Pusher-protocol WebSocket server at `BROADCAST_WEBSOCKET_PATH` (default `/app/{key}`).

The built-in WebSocket hub supports `pusher:connection_established`, `pusher:ping`/`pusher:pong`, `pusher:subscribe`/`pusher:unsubscribe`, HMAC signature verification for private and presence channels, `pusher:subscription_error` for server-side subscription rejections, `pusher_internal:member_added`/`pusher_internal:member_removed`, client whisper events (`client-*`) on authorized private and presence channels (with server-supplied `user_id` on presence whispers), `socket_id` exclusion, `MaxMessageBytes` enforcement, `MaxChannelsPerConnection` (`BROADCAST_WEBSOCKET_MAX_CHANNELS`, default `100`) enforcement, `MaxPresenceMembers` (`BROADCAST_WEBSOCKET_MAX_PRESENCE_MEMBERS`, default `1000`, `0` for unlimited) enforcement, Pusher 4xxx close codes (`4001` unknown app key, `4003` closed or deleted tenant, `4007` unsupported protocol version, `4100` outbound queue overflow or failed presence snapshot, `4101` paused tenant, `4200` server shutdown, `4201` pong timeout, `4301` payload too large), and idle connection timeout checks with server-initiated `pusher:ping` frames.
Connections supplying an unsupported `protocol` query parameter now receive close code `4007`, whereas Larasharp `0.4.0` accepted any value.
Each client outbound queue enforces a limit of `256` ordinary events, a separate limit of `8192` protected frames (`pusher_internal:subscription_succeeded`, `pusher_internal:member_added`, `pusher_internal:member_removed`, and replies to client messages such as `pusher:pong`, `pusher:error`, and `pusher:subscription_error`), and a `4 MB` total UTF-8 byte budget across all queued and currently sending frames, preserving enqueue order across all frames.
Presence `pusher_internal:subscription_succeeded` snapshots are queued as small per-channel markers and built when dequeued so they retain no queued memory and do not count against the `4 MB` byte budget, while still counting toward the `8192` protected frame limit; a single non-snapshot frame larger than `4 MB` is still allowed when nothing else is queued or being sent.
Duplicate `pusher_internal:subscription_succeeded` frames for an unchanged subscription on the same channel are skipped while one is already queued for that connection, and pending presence snapshots for channels the client has already unsubscribed from are skipped.
When the ordinary event count or byte budget is exceeded, the server drops the oldest ordinary events first.
If protected frames alone exceed the frame count or byte budget, the server closes the client with close code `4100` so `pusher-js` reconnects after a backoff delay and resynchronizes channel state.
If a client stops reading and blocks outbound sends, the idle monitor aborts the socket after the activity timeout plus the ping wait interval.
Cross-node client whispers are published concurrently by up to `32` workers with at most one publish in flight per sending connection to preserve per-sender order, bounded to `64` pending whispers per sender and `4096` total pending whispers with rate-limited drop warnings on overflow.
When the `4096` total pending limit is full, the publisher drops a pending whisper from the sender with the longest queue so flooding connections cannot starve other senders.
Because up to `32` backplane publishes run concurrently per node, the cross-node whisper throughput ceiling is about `32 / backplane latency` whispers per second per node.
During host shutdown, the server allows about 1 second to send the `4200` close frame and about 1 second to wait for the client's close reply before aborting unresponsive sockets, then publishes a single presence goodbye message (with a 2-second timeout) so peer servers remove its members immediately.
When Redis is configured, `RedisBroadcastingServiceProvider` registers `RedisBroadcastBackplane` automatically and subscribes lazily on the first WebSocket hub connection so channel events, client whispers, and cluster-wide presence state synchronize across multiple server nodes without opening idle Redis pub/sub subscriptions.
If subscribing to the backplane fails, the hub retries in the background with exponential backoff (1 second doubling to 30 seconds) while clients remain connected.
Every WebSocket server maintains the merged presence view in memory (its own local members plus one table per peer server) over `IBroadcastBackplane`, so the initial `here` snapshot in `pusher_internal:subscription_succeeded` includes all members across the cluster.
Each server emits `pusher_internal:member_added` only when a user transitions from absent to present in its merged view and `pusher_internal:member_removed` only when the user transitions from present to absent across all servers, so closing one tab on one server never reports a user as leaving while another tab remains open on any server.
`BROADCAST_WEBSOCKET_MAX_PRESENCE_MEMBERS` (default `1000`, `0` for unlimited) caps distinct users per presence channel against the merged view; additional distinct users are refused with `pusher:subscription_error` (`code: 4301`), while additional tabs of an already-present user are always accepted, and concurrent accepts on two servers at the same moment may exceed the limit slightly.

## Connecting with Laravel Echo

Install the unmodified `laravel-echo` and `pusher-js` packages in your frontend project.

```sh
npm install laravel-echo pusher-js
```

Use `pusher-js/with-encryption` in browser bundles whenever your client subscribes to `private-encrypted-*` channels.
In Node.js, the default `pusher-js` entry point already includes `tweetnacl` encryption support.
Set `VITE_REVERB_APP_KEY` or `VITE_PUSHER_APP_KEY` (`VITE_*_APP_KEY`) to the same value as `BROADCAST_WEBSOCKET_KEY`.

### Reverb Broadcaster Setup

```js
import Echo from 'laravel-echo';
import Pusher from 'pusher-js/with-encryption';

window.Pusher = Pusher;

export const echo = new Echo({
    broadcaster: 'reverb',
    key: import.meta.env.VITE_REVERB_APP_KEY,
    wsHost: import.meta.env.VITE_REVERB_HOST,
    wsPort: Number(import.meta.env.VITE_REVERB_PORT ?? 80),
    wssPort: Number(import.meta.env.VITE_REVERB_PORT ?? 443),
    forceTLS: (import.meta.env.VITE_REVERB_SCHEME ?? 'https') === 'https',
    enabledTransports: ['ws', 'wss'],
    authEndpoint: '/broadcasting/auth',
    bearerToken: authToken,
    auth: {
        headers: {
            Accept: 'application/json',
        },
    },
    namespace: false,
});
```

### Pusher Broadcaster Setup

```js
import Echo from 'laravel-echo';
import Pusher from 'pusher-js/with-encryption';

window.Pusher = Pusher;

export const echo = new Echo({
    broadcaster: 'pusher',
    key: import.meta.env.VITE_PUSHER_APP_KEY,
    cluster: 'mt1',
    wsHost: import.meta.env.VITE_PUSHER_HOST,
    wsPort: Number(import.meta.env.VITE_PUSHER_PORT ?? 80),
    wssPort: Number(import.meta.env.VITE_PUSHER_PORT ?? 443),
    forceTLS: (import.meta.env.VITE_PUSHER_SCHEME ?? 'https') === 'https',
    enabledTransports: ['ws', 'wss'],
    authEndpoint: '/broadcasting/auth',
    bearerToken: authToken,
    auth: {
        headers: {
            Accept: 'application/json',
        },
    },
    namespace: false,
});
```

### Event Names and Namespaces

Laravel Echo defaults to `namespace: 'App.Events'`, which prefixes non-dotted event names with `App\Events\`.
Larasharp broadcasts `BroadcastAs()` when overridden, or the C# event type name (for example `OrderShipped`) when `BroadcastAs()` returns `null`.
Set `namespace: false` in your Echo configuration to listen with `.listen('OrderShipped', handler)`, or prefix custom `BroadcastAs()` names with a leading dot such as `.listen('.order.shipped', handler)`.

### Cross-Origin (CORS) Configuration

When your frontend runs on a different origin from Larasharp, configure ASP.NET Core CORS to allow your frontend origin, the `POST` method on `/broadcasting/auth`, and the `Authorization`, `Content-Type`, and `X-Socket-ID` request headers.
Enable `AllowCredentials()` when authenticating `/broadcasting/auth` with cookies instead of `bearerToken`.
Point `authEndpoint` to the full backend URL (for example `https://api.example.com/broadcasting/auth`).

### Supported and Unsupported Features

Supported with unmodified `laravel-echo` and `pusher-js`:
- Public channels (`echo.channel(...)`), private channels (`echo.private(...)`), encrypted private channels (`echo.encryptedPrivate(...)`), and presence channels (`echo.join(...)`).
- Presence `here`, `joining`, and `leaving` callbacks with multi-tab deduplication per user ID.
- Client whispers (`whisper` / `listenForWhisper`) on private and presence channels.
- Sender exclusion (`DontBroadcastToCurrentUser() => true` / `toOthers`) via the `X-Socket-ID` header.
- Form-encoded and JSON `/broadcasting/auth` requests with `bearerToken` and custom `auth.headers`.
- Subscription error reporting via `.error(...)` for both HTTP auth failures and server-side `pusher:subscription_error` rejections.
- Pusher protocol v5-v7 handshake, bidirectional `pusher:ping`/`pusher:pong` heartbeats, automatic reconnect with resubscribe on `4100`/`4101`/`4200`/`4201`, and non-reconnecting refusal on `4001`/`4003`/`4007`/`4301`.
- Full UTF-8 Unicode payloads on both plain and encrypted channels.

### Oversized Frames and 4301 Recovery

Sending a single oversized whisper or client frame that exceeds `MaxMessageBytes` causes the server to send `pusher:error` (`4301`) and close the WebSocket connection with close code `4301`.
Because `pusher-js` treats close codes `4300` and above as a permanent refusal, it does not reconnect automatically.
All real-time updates on that Echo instance stop until the application calls `echo.connector.pusher.connect()` or reloads the page.
Validate whisper payload size before calling `.whisper(...)` so oversized frames are never sent, and record `4301` in the `error` handler before reconnecting from `disconnected` if you want to recover automatically.

```js
const MAX_WHISPER_BYTES = 8 * 1024;

function sendSafeWhisper(channel, eventName, payload) {
    const encodedBytes = new TextEncoder().encode(JSON.stringify(payload)).length;
    if (encodedBytes > MAX_WHISPER_BYTES) {
        return false;
    }
    channel.whisper(eventName, payload);
    return true;
}

let reconnectAfter4301 = false;

echo.connector.pusher.connection.bind('error', (err) => {
    const code = err?.data?.code ?? err?.error?.data?.code;
    if (code === 4301) {
        reconnectAfter4301 = true;
    }
});

echo.connector.pusher.connection.bind('disconnected', () => {
    if (reconnectAfter4301) {
        reconnectAfter4301 = false;
        setTimeout(() => echo.connector.pusher.connect(), 0);
    }
});
```

Deliberately unsupported on the built-in WebSocket server:
- Pusher user authentication (`pusher:signin` and `/broadcasting/user-auth`).
- Pusher `cache-*` channels.
- Legacy SockJS and HTTP streaming/polling fallback transports (always set `enabledTransports: ['ws', 'wss']`).
- Client whispers on `private-encrypted-*` channels (also disallowed by `pusher-js`).
- Pusher Cloud webhooks and HTTP REST query endpoints on the built-in server.

## Your own driver

Implement `IBroadcastDriver` and register it under the name of its connection:

```csharp
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;

public sealed class HttpBroadcastDriver(HttpClient http, Secret? masterKey, IIsolationScope isolation) : IBroadcastDriver
{
    public string Name => "http";

    public async Task BroadcastAsync(BroadcastMessage message, CancellationToken cancellationToken = default)
    {
        foreach (var delivery in message.Deliveries)
        {
            var body = new JsonObject
            {
                ["tenant"] = isolation.Current,
                ["channels"] = new JsonArray([.. delivery.Channels.Select(name => JsonValue.Create(name))]),
                ["event"] = message.EventName,
                ["data"] = delivery.DataJson,
                ["socket"] = message.SocketId,
            };
            using var content = new StringContent(body.ToJsonString(), new MediaTypeHeaderValue("application/json"));
            using var response = await http.PostAsync(new Uri("/events", UriKind.Relative), content, cancellationToken);
            response.EnsureSuccessStatusCode();
        }
    }

    public Task<BroadcastAuthResult> AuthorizeAsync(
        string channelName, string socketId, object? channelData = null, CancellationToken cancellationToken = default)
    {
        var sharedSecret = Channel.IsEncryptedPrivate(channelName)
            ? Convert.ToBase64String(BroadcastSigning.DeriveSharedSecret(masterKey, channelName, isolation.Current))
            : null;
        return Task.FromResult(BroadcastAuthResult.Allowed(auth: "", BroadcastSigning.SerializeChannelData(channelData), sharedSecret));
    }
}

services.AddKeyedSingleton<IBroadcastDriver>("http", (provider, _) => new HttpBroadcastDriver(
    new HttpClient { BaseAddress = new Uri("https://events.example.com") },
    provider.GetRequiredService<BroadcastOptions>().EncryptionMasterKey,
    provider.GetRequiredService<IIsolationScope>()));
```

`message.Deliveries` holds one delivery for each encrypted channel, then one delivery for all other channels.
Send `DataJson` unchanged, together with the tenant.
The channel names are equal in every tenant, so your service must deliver the event only to clients of that tenant.
It is already encrypted when `IsEncrypted` is true, and the driver cannot read the plain payload of an encrypted channel.
An event that cannot be encrypted fails before your driver is called.
Implement `ILocalBroadcastDriver` instead when your driver sends nothing, for example when it only counts events: it then needs no master key.

`AuthorizeAsync` runs after the application allowed the subscription.
Return `channelData` on presence channels, because the client reads its own member from it.
Clients of an encrypted channel cannot decrypt without the `shared_secret` in this answer.
Pass `isolation.Current` to `DeriveSharedSecret`, because each tenant has its own keys.
Return a signature in `auth` when your service checks subscriptions itself, for example with `BroadcastSigning.Authorize(...)`.

Call `BroadcastMessage.Prepare(channels, eventName, payload, encrypter)` to test your driver directly.

### Several drivers for one event

An event names one connection.
To send it through several drivers, register a driver that passes the same message on:

```csharp
public sealed class RedisAndSocketDriver(
    [FromKeyedServices("websocket")] IBroadcastDriver socket,
    [FromKeyedServices("redis")] IBroadcastDriver redis) : IBroadcastDriver
{
    public string Name => "both";

    public async Task BroadcastAsync(BroadcastMessage message, CancellationToken cancellationToken = default)
    {
        await socket.BroadcastAsync(message, cancellationToken);
        await redis.BroadcastAsync(message, cancellationToken);
    }

    public Task<BroadcastAuthResult> AuthorizeAsync(
        string channelName, string socketId, object? channelData = null, CancellationToken cancellationToken = default) =>
        socket.AuthorizeAsync(channelName, socketId, channelData, cancellationToken);
}
```

The message is serialized once, and encrypted once for each encrypted channel, however many drivers send it.
Each extra driver costs only its own network calls.
A call of `IBroadcaster.BroadcastAsync` for each connection serializes and encrypts the event again each time.
When the second driver fails, the first one has already sent the event, and a retry of the queued job sends it again.

> Breaking change: `IBroadcastDriver.BroadcastAsync` receives a `BroadcastMessage` instead of the channels and the plain payload.
> `BroadcastDelivery.Prepare` is gone, because `IBroadcaster` prepares every event.
> The constructors of the drivers no longer take an `IBroadcastEncrypter`.

## Testing with BroadcastFake

Replace `IBroadcaster` and `IBroadcastDriver` in tests with `BroadcastFake`:

```csharp
var fake = BroadcastFake.Register(services);
await broadcaster.BroadcastEventAsync(new OrderShipped(orderId, "TRK-1"));

fake.AssertSent<OrderShipped>();
fake.AssertSentOn($"private-orders.{orderId}");
fake.AssertSentTimes("order.shipped", 1);
```

The fake records events on encrypted channels without the encryption package, because it sends nothing.
`BroadcastRecord.PlainPayload` holds the payload for assertions, without encryption:

```csharp
fake.AssertSent<OrderShipped>(record => Equals(record.PlainPayload["TrackingCode"], "TRK-1"));
```

The `array` driver records the same in `Sent` when it is the connection of the event.
When your own driver passes an event with an encrypted channel on to it, `PlainPayload` throws an `InvalidOperationException`, and `Deliveries` holds the encrypted data.
Without this rule, any driver could read the plain payload through an `array` driver.

> Breaking change: `BroadcastRecord.Payload` is now `BroadcastRecord.PlainPayload`.

## NativeAOT

Trimming keeps the public properties of every event, so an event without `BroadcastWith()` sends the same payload as before.

NativeAOT turns reflection-based JSON off.
A payload, and the user information of a presence channel, can then hold only values of these types:

- `string`, `bool`, `char`, `Guid`, `JsonElement`.
- `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `float`, `double`, `decimal`.
- `DateOnly`, `TimeOnly`, `DateTime`, `DateTimeOffset`, `TimeSpan`.
- `T[]`, `List<T>` and `Dictionary<string, T>`, where `T` is `object`, `string`, `bool`, `int`, `long`, `double`, `decimal`, `Guid`, `DateOnly`, `DateTime`, `DateTimeOffset` or `JsonElement`.
- `byte[]`, which becomes base64 text.
- `Dictionary<string, object?>[]` and `List<Dictionary<string, object?>>`.

Any other type throws a `NotSupportedException` that names it, for example your own record, an enum or an ID type.
Convert such values in `BroadcastWith()`.

An application can turn reflection-based JSON on again with `JsonSerializerIsReflectionEnabledByDefault`.
Types nested in a payload are then not protected from trimming.
An anonymous object in a payload can become `{"x":{}}`, without a warning and without an error.
Use only the types above in a trimmed application, also when reflection-based JSON is on.

## Telemetry

`Larasharp.Broadcasting` emits standard `System.Diagnostics` spans and metrics under the `Larasharp.Broadcasting` source and meter:
- Span: `broadcast <event>` with tags `broadcast.driver`, `broadcast.event`, and `broadcast.channels.count`.
- Metrics: `broadcast.events`, `broadcast.errors`, `broadcast.duration` (ms), and `broadcast.connections`.
