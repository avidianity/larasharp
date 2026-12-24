using System.Collections.Concurrent;
using System.Diagnostics;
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
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Xunit;

namespace Larasharp.Tests.Feature.Broadcasting;

public sealed class EchoInteropTests
{
    private const string AppKey = "larasharp-interop-key";
    private const string AppSecret = "larasharp-interop-secret";
    private static readonly string MasterKeyBase64 = Convert.ToBase64String(Enumerable.Range(10, 32).Select(static i => (byte)i).ToArray());

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("reverb")]
    [InlineData("pusher")]
    public async Task RealLaravelEchoClientWorksEndToEnd(string broadcaster)
    {
        var (nodeExecutable, interopDir, scriptPath) = ResolveInteropPrerequisites();

        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, $"""

            BROADCAST_CONNECTION=websocket
            BROADCAST_WEBSOCKET_KEY={AppKey}
            BROADCAST_WEBSOCKET_SECRET={AppSecret}
            BROADCAST_WEBSOCKET_MAX_MESSAGE_BYTES=4096
            BROADCAST_ENCRYPTION_MASTER_KEY={MasterKeyBase64}
            """, Token);
        var options = ApplicationOptions.Load(fixture.PathName);
        var unknownKeyAttempts = 0;
        var socketCtsMap = new ConcurrentDictionary<string, CancellationTokenSource>(StringComparer.Ordinal);

        var sharedBackplane = new FaultyBackplane();
        await using var app = BuildInteropHost(options, socketCtsMap, () => Interlocked.Increment(ref unknownKeyAttempts), () => Volatile.Read(ref unknownKeyAttempts), sharedBackplane);
        await using var app2 = BuildInteropHost(options, new ConcurrentDictionary<string, CancellationTokenSource>(StringComparer.Ordinal), static () => { }, static () => 0, sharedBackplane);
        await app.StartAsync(Token);
        await app2.StartAsync(Token);
        try
        {
            var address = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            var address2 = new Uri(app2.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            var baseUrl = $"{address.Scheme}://{address.Host}:{address.Port}";
            var baseUrl2 = $"{address2.Scheme}://{address2.Host}:{address2.Port}";
            var (exitCode, stdout, stderr) = await RunNodeProcessAsync(
                nodeExecutable,
                [scriptPath, baseUrl, address.Host, address.Port.ToString(CultureInfo.InvariantCulture), AppKey, broadcaster, baseUrl2, address2.Host, address2.Port.ToString(CultureInfo.InvariantCulture)],
                interopDir,
                TimeSpan.FromSeconds(45),
                Token);

            Assert.True(exitCode == 0, $"Echo interop ({broadcaster}) failed with exit code {exitCode}.\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
            using var summary = JsonDocument.Parse(stdout.Trim().Split('\n')[^1]);
            Assert.Equal(broadcaster, summary.RootElement.GetProperty("broadcaster").GetString());
            var scenarios = summary.RootElement.GetProperty("scenarios").EnumerateArray().Select(e => e.GetString()).ToArray();
            Assert.Equal(
                [
                    "public",
                    "toOthers",
                    "private",
                    "whisper",
                    "private-encrypted",
                    "presence",
                    "concurrent-presence",
                    "numeric-presence",
                    "auth-failure",
                    "oversized-rejection",
                    "oversized-4301-recovery",
                    "unknown-key-no-reconnect",
                    "reconnect-resubscribe",
                    "leave",
                    "cluster-presence",
                ],
                scenarios);
        }
        finally
        {
            await app2.StopAsync(Token);
            await app.StopAsync(Token);
        }
    }

    private static WebApplication BuildInteropHost(
        ApplicationOptions options,
        ConcurrentDictionary<string, CancellationTokenSource> socketCtsMap,
        Action recordUnknownKey,
        Func<int> getUnknownKeyAttempts,
        IBroadcastBackplane backplane)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(backplane);
        var registry = new ProviderRegistry();
        registry.Register(builder.Services, new BroadcastingServiceProvider(RegisterChannels));
        registry.Attach(builder.Services);

        var app = builder.Build();
        app.UseWebSockets();
        app.Use((context, next) => HandleTestMiddlewareAsync(context, next, socketCtsMap, recordUnknownKey));
        app.UseBroadcastingSocketId();
        app.MapBroadcastingAuth();
        app.MapBroadcastingWebSockets();
        app.MapPost("/test/broadcast", HandleBroadcastTriggerAsync);
        app.MapPost("/test/numeric-presence-auth", HandleNumericPresenceAuthAsync);
        app.MapPost("/test/drop-socket", (Func<HttpContext, Task<IResult>>)(async context =>
        {
            using var doc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
            var socketId = doc.RootElement.TryGetProperty("socketId", out var prop) && prop.ValueKind == JsonValueKind.String
                ? prop.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(socketId) || !socketCtsMap.TryGetValue(socketId, out var cts))
                return Results.NotFound(new { error = "Unknown socket ID." });

            try
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return Results.NotFound(new { error = "Socket already closed." });
            }
            return Results.Ok(new { ok = true, socketId });
        }));
        app.MapGet("/test/stats", (BroadcastWebSocketHub hub) => Results.Ok(new
        {
            unknownKeyAttempts = getUnknownKeyAttempts(),
            connectedCount = hub.ConnectedCount,
        }));
        return app;
    }

    private static async Task<IResult> HandleNumericPresenceAuthAsync(HttpContext context, ApplicationOptions options)
    {
        if (context.User.Identity?.IsAuthenticated != true)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        string? channelName = null;
        string? socketId = null;
        if (context.Request.HasFormContentType)
        {
            var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
            channelName = form["channel_name"].FirstOrDefault();
            socketId = form["socket_id"].FirstOrDefault();
        }
        else
        {
            using var doc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
            channelName = doc.RootElement.TryGetProperty("channel_name", out var ch) ? ch.GetString() : null;
            socketId = doc.RootElement.TryGetProperty("socket_id", out var sid) ? sid.GetString() : null;
        }

        if (!BroadcastSigning.IsValidChannelName(channelName) || !BroadcastSigning.IsValidSocketId(socketId))
            return Results.BadRequest();

        var numericId = int.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!, CultureInfo.InvariantCulture);
        var channelData = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["user_id"] = numericId,
            ["user_info"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = numericId,
                ["name"] = context.User.Identity.Name,
            },
        };
        var auth = BroadcastSigning.Authorize(
            options.Broadcast.WebSocket.Key,
            options.Broadcast.WebSocket.Secret,
            channelName!,
            socketId!,
            channelData);
        return Results.Json(auth, BroadcastPayloadBuilder.JsonOptions);
    }

    private static void RegisterChannels(IBroadcastChannelRegistry channels)
    {
        channels.Channel("orders.{id}", (_, parameters) => parameters["id"] == "42");
        channels.Channel("header-check", (user, _) => user.FindFirstValue("custom_header") == "expected-value");
        channels.Channel("vault.{id}", (_, parameters) => parameters["id"] == "7");
        channels.Channel("chat.{room}", (user, _, _) => Task.FromResult<object?>(new
        {
            id = user.FindFirstValue(ClaimTypes.NameIdentifier),
            name = user.Identity?.Name,
        }));
        channels.Channel("oversized.{room}", (user, _, _) => Task.FromResult<object?>(new
        {
            id = user.FindFirstValue(ClaimTypes.NameIdentifier),
            bio = new string('x', 5000),
        }));
    }

    private static async Task HandleTestMiddlewareAsync(
        HttpContext context,
        RequestDelegate next,
        ConcurrentDictionary<string, CancellationTokenSource> socketCtsMap,
        Action recordUnknownKey)
    {
        if (context.Request.Path.StartsWithSegments("/app/unknown-app-key", StringComparison.Ordinal))
            recordUnknownKey();

        ApplyBearerUser(context);

        if (context.WebSockets.IsWebSocketRequest
            && context.Request.Path.StartsWithSegments($"/app/{AppKey}", StringComparison.Ordinal))
        {
            using var dropCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            string? registeredSocketId = null;
            var originalFeature = context.Features.Get<IHttpWebSocketFeature>()!;
            context.Features.Set<IHttpWebSocketFeature>(new ObservingWebSocketFeature(originalFeature, socketId =>
            {
                registeredSocketId = socketId;
                socketCtsMap[socketId] = dropCts;
            }));
            var originalAborted = context.RequestAborted;
            context.RequestAborted = dropCts.Token;
            try
            {
                await next(context).ConfigureAwait(false);
            }
            finally
            {
                context.RequestAborted = originalAborted;
                context.Features.Set(originalFeature);
                if (registeredSocketId is not null)
                    socketCtsMap.TryRemove(registeredSocketId, out _);
            }
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    private static void ApplyBearerUser(HttpContext context)
    {
        var token = context.Request.Headers.Authorization.ToString();
        (string? Id, string? Name) identity = token switch
        {
            "Bearer token-alice" => ("101", "Alice"),
            "Bearer token-bob" => ("202", "Bob"),
            _ when token.StartsWith("Bearer token-user-", StringComparison.Ordinal) =>
                (token["Bearer token-user-".Length..], $"User-{token["Bearer token-user-".Length..]}"),
            _ => default,
        };
        if (identity.Id is null || identity.Name is null)
            return;

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, identity.Id),
            new(ClaimTypes.Name, identity.Name),
        };
        var customHeader = context.Request.Headers["X-Custom-Auth"].FirstOrDefault();
        if (!string.IsNullOrEmpty(customHeader))
            claims.Add(new Claim("custom_header", customHeader));
        context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }

    private static async Task<IResult> HandleBroadcastTriggerAsync(HttpContext context, IBroadcaster broadcaster)
    {
        using var doc = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
        var root = doc.RootElement;
        var channel = root.GetProperty("channel").GetString()!;
        var toOthers = root.TryGetProperty("toOthers", out var toOthersProp) && toOthersProp.GetBoolean();
        if (root.TryGetProperty("useEvent", out var useEventProp) && useEventProp.GetBoolean())
        {
            var orderId = root.GetProperty("orderId").GetString()!;
            await broadcaster.BroadcastEventAsync(new OrderShipped(channel, orderId, toOthers), cancellationToken: context.RequestAborted).ConfigureAwait(false);
            return Results.Ok(new { ok = true });
        }

        var eventName = root.GetProperty("event").GetString()!;
        var payload = BroadcastPayloadBuilder.DeserializePayload(root.GetProperty("payload").GetRawText());
        var socketId = toOthers ? broadcaster.GetCurrentSocketId() : null;
        await broadcaster.BroadcastAsync([channel], eventName, payload, socketId: socketId, cancellationToken: context.RequestAborted).ConfigureAwait(false);
        return Results.Ok(new { ok = true });
    }

    private static (string NodeExecutable, string InteropDir, string ScriptPath) ResolveInteropPrerequisites()
    {
        var repoRoot = FindRepoRoot();
        var interopDir = Path.Combine(repoRoot, "tests", "Interop", "Echo");
        var scriptPath = Path.Combine(interopDir, "echo-interop.mjs");
        var nodeModulesPath = Path.Combine(interopDir, "node_modules");
        var nodeExecutable = FindNodeExecutable();
        var requireInterop = string.Equals(Environment.GetEnvironmentVariable("CI"), "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Environment.GetEnvironmentVariable("LARASHARP_REQUIRE_ECHO_INTEROP"), "1", StringComparison.Ordinal);

        if (nodeExecutable is null || !Directory.Exists(nodeModulesPath))
        {
            var reason = $"Echo interop prerequisites missing (node={(nodeExecutable is not null ? "found" : "missing")}, "
                + $"node_modules={(Directory.Exists(nodeModulesPath) ? "found" : "missing")}). "
                + "Install Node 26 and run 'npm ci --prefix tests/Interop/Echo'.";
            if (requireInterop)
                Assert.Fail(reason);
            Assert.Skip(reason);
        }

        return (nodeExecutable!, interopDir, scriptPath);
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunNodeProcessAsync(
        string nodeExecutable,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = nodeExecutable,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in arguments)
            startInfo.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Process exited concurrently.
            }
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return (process.ExitCode, stdout, stderr);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Larasharp.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Unable to locate repository root containing Larasharp.slnx.");
    }

    private static string? FindNodeExecutable()
    {
        var candidates = OperatingSystem.IsWindows() ? new[] { "node.exe", "node" } : new[] { "node" };
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in candidates)
            {
                var fullPath = Path.Combine(directory, name);
                if (File.Exists(fullPath))
                    return fullPath;
            }
        }
        return null;
    }

    private sealed class ObservingWebSocketFeature(IHttpWebSocketFeature inner, Action<string> onSocketId) : IHttpWebSocketFeature
    {
        public bool IsWebSocketRequest => inner.IsWebSocketRequest;

        public async Task<WebSocket> AcceptAsync(WebSocketAcceptContext context)
        {
            var socket = await inner.AcceptAsync(context).ConfigureAwait(false);
            return new ObservingWebSocket(socket, onSocketId);
        }
    }

    private sealed class ObservingWebSocket(WebSocket inner, Action<string> onSocketId) : WebSocket
    {
        private int observed;

        public override WebSocketCloseStatus? CloseStatus => inner.CloseStatus;
        public override string? CloseStatusDescription => inner.CloseStatusDescription;
        public override WebSocketState State => inner.State;
        public override string? SubProtocol => inner.SubProtocol;

        public override void Abort() => inner.Abort();
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
            inner.CloseAsync(closeStatus, statusDescription, cancellationToken);
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
            inner.CloseOutputAsync(closeStatus, statusDescription, cancellationToken);
        public override void Dispose() => inner.Dispose();
        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) =>
            inner.ReceiveAsync(buffer, cancellationToken);
        public override ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken) =>
            inner.ReceiveAsync(buffer, cancellationToken);

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            TryObserveSocketId(buffer, messageType);
            return inner.SendAsync(buffer, messageType, endOfMessage, cancellationToken);
        }

        public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            TryObserveSocketId(buffer.Span, messageType);
            return inner.SendAsync(buffer, messageType, endOfMessage, cancellationToken);
        }

        private void TryObserveSocketId(ReadOnlySpan<byte> payload, WebSocketMessageType messageType)
        {
            if (messageType != WebSocketMessageType.Text || Volatile.Read(ref observed) != 0)
                return;
            var text = Encoding.UTF8.GetString(payload);
            if (!text.Contains("pusher:connection_established", StringComparison.Ordinal))
                return;
            using var doc = JsonDocument.Parse(text);
            using var data = JsonDocument.Parse(doc.RootElement.GetProperty("data").GetString()!);
            if (data.RootElement.TryGetProperty("socket_id", out var idProp)
                && idProp.GetString() is { Length: > 0 } socketId
                && Interlocked.Exchange(ref observed, 1) == 0)
            {
                onSocketId(socketId);
            }
        }
    }

    private sealed record OrderShipped(string TargetChannel, string OrderId, bool ExcludeSender) : IShouldBroadcast
    {
        public IReadOnlyList<Channel> BroadcastOn() => [new Channel(TargetChannel)];
        public bool DontBroadcastToCurrentUser() => ExcludeSender;
    }
}
