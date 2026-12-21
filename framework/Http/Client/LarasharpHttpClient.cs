using Microsoft.Extensions.Options;
using System.Text.Json;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace Larasharp.Framework.Http.Client;

internal sealed class LarasharpHttpClient : HttpClientBase
{
    private readonly Func<string?, HttpClient> clientFactory;
    private readonly JsonSerializerOptions jsonOptions;
    private readonly TimeProvider time;

    public LarasharpHttpClient(
        IHttpClientFactory factory,
        IOptions<HttpJsonOptions>? jsonOptions = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        clientFactory = name => factory.CreateClient(name ?? Options.DefaultName);
        this.jsonOptions = jsonOptions?.Value.SerializerOptions ?? HttpClientResponse.DefaultJsonOptions;
        this.time = time ?? TimeProvider.System;
    }

    public override PendingHttpRequest Request(string? clientName = null) =>
        new(clientFactory, jsonOptions, time, clientName);
}
