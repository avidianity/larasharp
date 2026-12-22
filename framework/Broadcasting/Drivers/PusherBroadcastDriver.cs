using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Broadcasting.Drivers;

/// <summary>Zero-dependency Pusher and Reverb HTTP REST broadcast driver with HMAC-SHA256 request and channel signing.</summary>
public sealed class PusherBroadcastDriver : IBroadcastDriver
{
    private const int MaxChannelsPerRequest = 100;

    private readonly HttpClient http;
    private readonly PusherBroadcastOptions options;
    private readonly TimeProvider time;

    public PusherBroadcastDriver(
        HttpClient http,
        PusherBroadcastOptions options,
        TimeProvider? time = null,
        string name = "pusher")
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        this.http = http;
        this.options = options;
        this.time = time ?? TimeProvider.System;
        Name = name;
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <inheritdoc />
    public async Task BroadcastAsync(
        IReadOnlyList<string> channels,
        string eventName,
        IReadOnlyDictionary<string, object?> payload,
        string? socketId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentNullException.ThrowIfNull(payload);
        if (channels.Count == 0)
            return;

        var dataJson = BroadcastPayloadBuilder.SerializePayload(payload);
        var path = $"/apps/{Uri.EscapeDataString(options.AppId)}/events";
        var host = string.IsNullOrWhiteSpace(options.Host) ? $"api-{options.Cluster}.pusher.com" : options.Host;
        var baseUrl = $"{options.Scheme}://{host}:{options.Port}";

        for (var offset = 0; offset < channels.Count; offset += MaxChannelsPerRequest)
        {
            var count = Math.Min(MaxChannelsPerRequest, channels.Count - offset);
            var batch = new string[count];
            for (var i = 0; i < count; i++)
                batch[i] = channels[offset + i];

            var body = new Dictionary<string, object?>(4, StringComparer.Ordinal)
            {
                ["name"] = eventName,
                ["channels"] = batch,
                ["data"] = dataJson,
            };
            if (!string.IsNullOrWhiteSpace(socketId))
                body["socket_id"] = socketId;

            var bodyBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body, BroadcastPayloadBuilder.JsonOptions));
            var query = BroadcastSigning.BuildRestQueryString(options.Key, options.Secret, path, bodyBytes, time.GetUtcNow());
            var uri = new Uri($"{baseUrl}{path}?{query}");

            using var content = new ByteArrayContent(bodyBytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var detail = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw new HttpRequestException(
                    $"Pusher broadcast failed with HTTP {(int)response.StatusCode}: {detail}",
                    inner: null,
                    response.StatusCode);
            }
        }
    }

    /// <inheritdoc />
    public Task<BroadcastAuthResult> AuthorizeAsync(
        string channelName,
        string socketId,
        object? channelData = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(BroadcastSigning.Authorize(options.Key, options.Secret, channelName, socketId, channelData));
    }
}
