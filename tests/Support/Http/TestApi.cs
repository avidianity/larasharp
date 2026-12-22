using Larasharp.App.Bootstrap;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Bootstrap;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Support.Http;

/// <summary>Runs the real host on a temporary loopback port with test-only routes and sends real HTTP requests.</summary>
internal static class TestApi
{
    public static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Builds the host with the synthetic test routes unless another setup is given.</summary>
    public static WebApplication Create(ApplicationBuilderOptions? setup = null, string environment = "Testing")
    {
        var app = Application.Configure().CreateWeb(["--environment", environment, "--Logging:Console:LogLevel:Default=None"],
            setup ?? Widgets.Setup());
        app.Urls.Add("http://127.0.0.1:0");
        return app;
    }

    /// <summary>Starts the host and returns a client for its address.</summary>
    public static async Task<HttpClient> StartClientAsync(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        await app.StartAsync(Cancellation).ConfigureAwait(false);
        return new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    }

    public static T Service<T>(this WebApplication app)
        where T : notnull => app.Services.GetRequiredService<T>();

    public static Task<HttpResponseMessage> GetPathAsync(this HttpClient client, string path) =>
        client.GetAsync(new Uri(path, UriKind.Relative), Cancellation);

    public static async Task<HttpResponseMessage> SendJsonAsync(
        this HttpClient client,
        HttpMethod method,
        string path,
        string? json = null,
        string? idempotencyKey = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (json is not null)
        {
            request.Content = new StringContent(json, Encoding.UTF8, new MediaTypeHeaderValue("application/json"));
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add(IdempotencyMiddleware.Header, idempotencyKey);
        }

        return await client.SendAsync(request, Cancellation).ConfigureAwait(false);
    }

    public static async Task<JsonObject> ReadAsync(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var text = await response.Content.ReadAsStringAsync(Cancellation).ConfigureAwait(false);
        return JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("Expected a JSON object: " + text);
    }

    public static JsonObject Errors(JsonObject body) => body["errors"]?.AsObject() ?? [];

    public static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();
}
