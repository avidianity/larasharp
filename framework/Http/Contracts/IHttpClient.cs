using System.Diagnostics.CodeAnalysis;
using HttpClientResponse = Larasharp.Framework.Http.Client.HttpClientResponse;
using PendingHttpRequest = Larasharp.Framework.Http.Client.PendingHttpRequest;

namespace Larasharp.Framework.Http.Contracts;

/// <summary>Fluent outbound HTTP client inspired by Laravel's <c>Http</c> facade.</summary>
[SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "Fluent HTTP client intentionally accepts string URLs like Laravel's Http client.")]
public interface IHttpClient
{
    PendingHttpRequest Request(string? clientName = null);

    PendingHttpRequest BaseUrl(string baseUrl);

    PendingHttpRequest WithToken(string token, string type = "Bearer");

    PendingHttpRequest WithBasicAuth(string username, string password);

    PendingHttpRequest WithHeader(string name, string value);

    PendingHttpRequest WithHeaders(IEnumerable<KeyValuePair<string, string>> headers);

    PendingHttpRequest Accept(string mediaType);

    PendingHttpRequest AcceptJson();

    PendingHttpRequest AcceptToon();

    PendingHttpRequest AsJson();

    PendingHttpRequest AsToon();

    PendingHttpRequest AsForm();

    PendingHttpRequest WithQuery(IEnumerable<KeyValuePair<string, string?>> parameters);

    PendingHttpRequest Timeout(TimeSpan timeout);

    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Matches Laravel Http::retry(times, delay, when) parameter name.")]
    PendingHttpRequest Retry(int times, TimeSpan? delay = null, Func<HttpClientResponse?, Exception?, bool>? when = null);

    Task<HttpClientResponse> GetAsync(string url, CancellationToken cancellationToken = default);

    Task<HttpClientResponse> PostAsync(string url, object? body = null, CancellationToken cancellationToken = default);

    Task<HttpClientResponse> PutAsync(string url, object? body = null, CancellationToken cancellationToken = default);

    Task<HttpClientResponse> PatchAsync(string url, object? body = null, CancellationToken cancellationToken = default);

    Task<HttpClientResponse> DeleteAsync(string url, object? body = null, CancellationToken cancellationToken = default);

    Task<HttpClientResponse> SendAsync(HttpMethod method, string url, object? body = null, CancellationToken cancellationToken = default);
}
