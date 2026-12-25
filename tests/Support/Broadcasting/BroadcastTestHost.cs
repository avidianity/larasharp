using System.Net;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Xunit;

namespace Larasharp.Tests.Support.Broadcasting;

internal static class BroadcastTestHost
{
    internal static void RegisterChatChannel(IBroadcastChannelRegistry channels) =>
        channels.Channel("chat.{room}", (user, _, _) => Task.FromResult<object?>(new Dictionary<string, object?>
        {
            ["id"] = user.FindFirstValue(ClaimTypes.NameIdentifier),
            ["name"] = user.Identity?.Name,
        }));

    internal static WebApplication BuildWebSocketHost(
        ApplicationOptions options,
        Action<IBroadcastChannelRegistry> configureChannels,
        IBroadcastBackplane? backplane = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(options);
        if (backplane is not null)
            builder.Services.AddSingleton(backplane);
        var providerRegistry = new ProviderRegistry();
        providerRegistry.Register(builder.Services, new BroadcastingServiceProvider(configureChannels));
        providerRegistry.Register(builder.Services, new EncryptionBroadcastingServiceProvider());
        providerRegistry.Attach(builder.Services);

        var app = builder.Build();
        app.UseWebSockets();
        app.Use((context, next) =>
        {
            if (context.Request.Headers.TryGetValue("X-Test-User", out var userId))
            {
                var name = context.Request.Headers["X-Test-Name"].FirstOrDefault() ?? userId.ToString();
                context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                    new Claim(ClaimTypes.Name, name),
                ], "Test"));
            }
            return next(context);
        });
        app.UseBroadcastingSocketId();
        app.MapBroadcastingAuth();
        app.MapBroadcastingWebSockets();
        return app;
    }

    internal static (Uri BaseAddress, Uri WebSocketUri) GetServerEndpoints(WebApplication app, string appKey)
    {
        var baseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        return (baseAddress, new Uri($"ws://{baseAddress.Host}:{baseAddress.Port}/app/{appKey}"));
    }

    internal static string ReadSocketId(JsonElement established)
    {
        Assert.Equal("pusher:connection_established", established.GetProperty("event").GetString());
        using var inner = JsonDocument.Parse(established.GetProperty("data").GetString()!);
        return inner.RootElement.GetProperty("socket_id").GetString()!;
    }

    internal static Task SendJsonAsync(ClientWebSocket socket, object payload, CancellationToken cancellationToken) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)), WebSocketMessageType.Text, endOfMessage: true, cancellationToken);

    internal static async Task<JsonElement> ReceiveJsonAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var buffer = new byte[8192];
        using var stream = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, timeout.Token).ConfigureAwait(false);
            await stream.WriteAsync(buffer.AsMemory(0, result.Count), timeout.Token).ConfigureAwait(false);
        }
        while (!result.EndOfMessage);

        using var doc = JsonDocument.Parse(stream.ToArray());
        return doc.RootElement.Clone();
    }

    internal static async Task<WebSocketReceiveResult> ReceiveCloseAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var buffer = new byte[4096];
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, timeout.Token).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
                return result;
        }
    }

    internal static async Task<(string Auth, string? ChannelData)> AuthorizeFormAsync(
        HttpClient http, string userId, string userName, string channel, string socketId, CancellationToken cancellationToken)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["channel_name"] = channel,
            ["socket_id"] = socketId,
        });
        return await SendAuthRequestAsync(http, userId, userName, content, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<(string Auth, string? ChannelData)> AuthorizeJsonAsync(
        HttpClient http, string userId, string userName, string channel, string socketId, CancellationToken cancellationToken)
    {
        using var content = JsonContent.Create(new { channel_name = channel, socket_id = socketId });
        return await SendAuthRequestAsync(http, userId, userName, content, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<(string Auth, string? ChannelData)> SendAuthRequestAsync(
        HttpClient http, string userId, string userName, HttpContent content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/broadcasting/auth") { Content = content };
        request.Headers.Add("X-Test-User", userId);
        request.Headers.Add("X-Test-Name", userName);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        var auth = doc.RootElement.GetProperty("auth").GetString()!;
        var channelData = doc.RootElement.TryGetProperty("channel_data", out var cd) ? cd.GetString() : null;
        return (auth, channelData);
    }
}
