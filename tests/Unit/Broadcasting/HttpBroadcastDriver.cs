using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Tests.Unit.Broadcasting;

#pragma warning disable CA1062, CA1515, CA2007 // This is the code of docs/broadcasting.md, as an application writes it.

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
