using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Broadcasting.Drivers;

/// <summary>Zero-dependency Pusher and Reverb HTTP REST broadcast driver with HMAC-SHA256 request and channel signing.</summary>
public sealed class PusherBroadcastDriver : IBroadcastDriver
{
    private const int MaxChannelsPerRequest = 100;

    private readonly HttpClient http;
    private readonly PusherBroadcastOptions options;
    private readonly TimeProvider time;
    private readonly Secret? encryptionMasterKey;
    private readonly IIsolationScope isolation;

    public PusherBroadcastDriver(
        HttpClient http,
        PusherBroadcastOptions options,
        TimeProvider? time = null,
        string name = "pusher")
        : this(http, options, time, name, encryptionMasterKey: null)
    {
    }

    public PusherBroadcastDriver(
        HttpClient http,
        PusherBroadcastOptions options,
        TimeProvider? time,
        string name,
        Secret? encryptionMasterKey,
        IIsolationScope? isolationScope = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        this.http = http;
        this.options = options;
        this.time = time ?? TimeProvider.System;
        this.encryptionMasterKey = encryptionMasterKey;
        isolation = isolationScope ?? NullIsolationScope.Instance;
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
        EnsureUnscoped();
        BroadcastPayloadBuilder.ValidateEventName(eventName);
        var (plainChannels, encryptedDeliveries, dataJson) = BroadcastSigning.PrepareDeliveries(
            channels, eventName, payload, encryptionMasterKey);
        if (plainChannels.Count == 0 && encryptedDeliveries.Count == 0)
            return;

        var path = $"/apps/{Uri.EscapeDataString(options.AppId)}/events";
        var host = string.IsNullOrWhiteSpace(options.Host) ? $"api-{options.Cluster}.pusher.com" : options.Host;
        var baseUrl = $"{options.Scheme}://{host}:{options.Port}";

        foreach (var (channel, encryptedJson) in encryptedDeliveries)
            await SendBatchAsync(baseUrl, path, [channel], eventName, encryptedJson, socketId, cancellationToken).ConfigureAwait(false);

        for (var offset = 0; offset < plainChannels.Count; offset += MaxChannelsPerRequest)
        {
            var count = Math.Min(MaxChannelsPerRequest, plainChannels.Count - offset);
            var batch = new string[count];
            for (var i = 0; i < count; i++)
                batch[i] = plainChannels[offset + i];

            await SendBatchAsync(baseUrl, path, batch, eventName, dataJson, socketId, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<BroadcastAuthResult> AuthorizeAsync(
        string channelName,
        string socketId,
        object? channelData = null,
        CancellationToken cancellationToken = default)
    {
        EnsureUnscoped();
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(BroadcastSigning.Authorize(
            options.Key, options.Secret, channelName, socketId, channelData, encryptionMasterKey));
    }

    /// <summary>The service sees one application with one set of channel names, and its clients see the names that it delivers.</summary>
    private void EnsureUnscoped()
    {
        if (isolation.Current is not null)
        {
            throw new InvalidOperationException(
                $"Broadcast driver '{Name}' cannot keep the channels of tenants apart. Set BROADCAST_CONNECTION=websocket for broadcasts inside a tenant.");
        }
    }

    private async Task SendBatchAsync(
        string baseUrl,
        string path,
        string[] batch,
        string eventName,
        string dataJson,
        string? socketId,
        CancellationToken cancellationToken)
    {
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
