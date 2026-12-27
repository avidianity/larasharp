using System.Text.Json;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Http.RateLimiting;

namespace Larasharp.Framework.Broadcasting.Server;

/// <summary>Opt-in ASP.NET Core middleware and endpoint mappings for channel auth and the Pusher-protocol WebSocket server.</summary>
public static class BroadcastEndpointExtensions
{
    public const string SocketIdHeader = "X-Socket-ID";

    /// <summary>Reads <c>X-Socket-ID</c> from incoming requests into the ambient <see cref="IBroadcaster"/> scope.</summary>
    public static IApplicationBuilder UseBroadcastingSocketId(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.NeedsIsolationScope(nameof(UseBroadcastingSocketId)).Use(async (context, next) =>
        {
            var broadcaster = context.RequestServices.GetService<IBroadcaster>();
            var socketId = context.Request.Headers[SocketIdHeader].FirstOrDefault();
            if (broadcaster is null || string.IsNullOrWhiteSpace(socketId))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            using var scope = broadcaster.SetCurrentSocketId(socketId);
            await next(context).ConfigureAwait(false);
        });
    }

    /// <summary>Maps the opt-in broadcasting channel authorization endpoint (default <c>POST /broadcasting/auth</c>).</summary>
    public static IEndpointConventionBuilder MapBroadcastingAuth(
        this IEndpointRouteBuilder endpoints,
        string pattern = "/broadcasting/auth")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        return endpoints.NeedsIsolationScope(nameof(MapBroadcastingAuth)).MapPost(pattern, HandleAuthAsync)
            .WithMetadata(new BroadcastEndpointMetadata());
    }

    /// <summary>Maps the opt-in built-in Pusher-protocol WebSocket endpoint (default <c>GET /app/{key}</c>).</summary>
    public static IEndpointConventionBuilder MapBroadcastingWebSockets(
        this IEndpointRouteBuilder endpoints,
        string? pattern = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var broadcast = endpoints.ServiceProvider.GetService<BroadcastOptions>();
        broadcast?.CheckWebSocketCredentials(endpoints.ServiceProvider);
        var path = pattern
            ?? broadcast?.WebSocket.Path
            ?? "/app/{key}";
        return endpoints.NeedsIsolationScope(nameof(MapBroadcastingWebSockets)).MapGet(path, HandleWebSocketAsync)
            .WithMetadata(new BroadcastEndpointMetadata())
            .WithMetadata(new BroadcastScopeRefusal())
            .WithMetadata(new ScopeSocketMetadata())
            .WithMetadata(new DisableThrottleAttribute());
    }

    private static async Task HandleAuthAsync(HttpContext context)
    {
        var broadcaster = context.RequestServices.GetRequiredService<IBroadcaster>();
        var headerSocket = context.Request.Headers[SocketIdHeader].FirstOrDefault();
        using var socketScope = string.IsNullOrWhiteSpace(headerSocket)
            ? null
            : broadcaster.SetCurrentSocketId(headerSocket);

        var (channelName, socketId) = await ReadAuthParametersAsync(context).ConfigureAwait(false);
        socketId ??= headerSocket;
        if (!BroadcastSigning.IsValidChannelName(channelName) || !BroadcastSigning.IsValidSocketId(socketId))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var result = await broadcaster.AuthorizeAsync(context.User, channelName!, socketId!, context.RequestAborted).ConfigureAwait(false);
        if (!result.Authorized)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var maxMessageBytes = context.RequestServices.GetService<BroadcastOptions>()?.WebSocket.MaxMessageBytes ?? 65_536;
        if (!string.IsNullOrEmpty(result.ChannelData)
            && maxMessageBytes > 0
            && BroadcastProtocol.MeasureSubscribeFrameBytes(channelName!, result.Auth, result.ChannelData) > maxMessageBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            return;
        }

        context.Response.StatusCode = StatusCodes.Status200OK;
        await context.Response.WriteAsJsonAsync(result, BroadcastJson.TypeInfo<BroadcastAuthResult>(), cancellationToken: context.RequestAborted).ConfigureAwait(false);
    }

    private static async Task HandleWebSocketAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var key = context.Request.RouteValues.TryGetValue("key", out var routeKey)
            ? routeKey?.ToString() ?? ""
            : "";
        var protocol = context.Request.Query["protocol"].FirstOrDefault();
        var hub = context.RequestServices.GetRequiredService<BroadcastWebSocketHub>();
        // A public key that found the isolation scope replaces the application key, which every scope shares.
        if (key == context.Features.Get<ScopeKey>()?.Value)
            key = hub.ApplicationKey;
        var lifetime = context.RequestServices.GetService<IHostApplicationLifetime>();
        using var linkedCts = lifetime is not null
            ? CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping)
            : null;
        var connectionToken = linkedCts?.Token ?? context.RequestAborted;
        using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        await hub.HandleConnectionAsync(socket, key, protocol, connectionToken).ConfigureAwait(false);
    }

    private static Task<(string? ChannelName, string? SocketId)> ReadAuthParametersAsync(HttpContext context)
    {
        if (context.Request.HasFormContentType)
            return ReadFormAuthAsync(context);
        if (context.Request.ContentType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true)
            return ReadJsonAuthAsync(context);
        return Task.FromResult<(string?, string?)>((null, null));
    }

    private static async Task<(string? ChannelName, string? SocketId)> ReadFormAuthAsync(HttpContext context)
    {
        try
        {
            var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
            return (form["channel_name"].FirstOrDefault(), form["socket_id"].FirstOrDefault());
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or BadHttpRequestException)
        {
            return (null, null);
        }
    }

    private static async Task<(string? ChannelName, string? SocketId)> ReadJsonAuthAsync(HttpContext context)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return (null, null);
            var channel = document.RootElement.TryGetProperty("channel_name", out var ch) && ch.ValueKind == JsonValueKind.String
                ? ch.GetString() : null;
            var socket = document.RootElement.TryGetProperty("socket_id", out var sid) && sid.ValueKind == JsonValueKind.String
                ? sid.GetString() : null;
            return (channel, socket);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }
}
