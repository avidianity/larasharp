using Larasharp.Framework.Http.Contracts;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Http.Client;

/// <summary>Base implementation forwarding fluent <see cref="IHttpClient"/> shortcuts to <see cref="Request"/>.</summary>
[SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "Fluent HTTP client intentionally accepts string URLs like Laravel's Http client.")]
public abstract class HttpClientBase : IHttpClient
{
    public abstract PendingHttpRequest Request(string? clientName = null);

    public PendingHttpRequest BaseUrl(string baseUrl) => Request().BaseUrl(baseUrl);

    public PendingHttpRequest WithToken(string token, string type = "Bearer") => Request().WithToken(token, type);

    public PendingHttpRequest WithBasicAuth(string username, string password) => Request().WithBasicAuth(username, password);

    public PendingHttpRequest WithHeader(string name, string value) => Request().WithHeader(name, value);

    public PendingHttpRequest WithHeaders(IEnumerable<KeyValuePair<string, string>> headers) => Request().WithHeaders(headers);

    public PendingHttpRequest Accept(string mediaType) => Request().Accept(mediaType);

    public PendingHttpRequest AcceptJson() => Request().AcceptJson();

    public PendingHttpRequest AcceptToon() => Request().AcceptToon();

    public PendingHttpRequest AsJson() => Request().AsJson();

    public PendingHttpRequest AsToon() => Request().AsToon();

    public PendingHttpRequest AsForm() => Request().AsForm();

    public PendingHttpRequest WithQuery(IEnumerable<KeyValuePair<string, string?>> parameters) => Request().WithQuery(parameters);

    public PendingHttpRequest Timeout(TimeSpan timeout) => Request().Timeout(timeout);

    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Matches Laravel Http::retry(times, delay, when) parameter name.")]
    public PendingHttpRequest Retry(int times, TimeSpan? delay = null, Func<HttpClientResponse?, Exception?, bool>? when = null) =>
        Request().Retry(times, delay, when);

    public Task<HttpClientResponse> GetAsync(string url, CancellationToken cancellationToken = default) =>
        Request().GetAsync(url, cancellationToken);

    public Task<HttpClientResponse> PostAsync(string url, object? body = null, CancellationToken cancellationToken = default) =>
        Request().PostAsync(url, body, cancellationToken);

    public Task<HttpClientResponse> PutAsync(string url, object? body = null, CancellationToken cancellationToken = default) =>
        Request().PutAsync(url, body, cancellationToken);

    public Task<HttpClientResponse> PatchAsync(string url, object? body = null, CancellationToken cancellationToken = default) =>
        Request().PatchAsync(url, body, cancellationToken);

    public Task<HttpClientResponse> DeleteAsync(string url, object? body = null, CancellationToken cancellationToken = default) =>
        Request().DeleteAsync(url, body, cancellationToken);

    public Task<HttpClientResponse> SendAsync(HttpMethod method, string url, object? body = null, CancellationToken cancellationToken = default) =>
        Request().SendAsync(method, url, body, cancellationToken);
}
