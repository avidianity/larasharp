using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Http.Client;

/// <summary>Immutable fluent HTTP request builder supporting auth, headers, query parameters, retries, and timeouts.</summary>
[SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "Fluent HTTP client intentionally accepts string URLs like Laravel's Http client.")]
public sealed class PendingHttpRequest
{
    private static readonly ImmutableDictionary<string, string> EmptyHeaders =
        ImmutableDictionary.Create<string, string>(StringComparer.OrdinalIgnoreCase);

    private readonly RequestState state;

    public PendingHttpRequest(
        Func<string?, HttpClient> clientFactory,
        JsonSerializerOptions? jsonOptions = null,
        TimeProvider? time = null,
        string? clientName = null)
        : this(new RequestState(
            clientFactory ?? throw new ArgumentNullException(nameof(clientFactory)),
            HttpClientResponse.ForOutbound(jsonOptions),
            time ?? TimeProvider.System,
            clientName,
            BaseUrl: null,
            EmptyHeaders,
            [],
            BodyFormat: RequestBodyFormat.Json,
            RawBody: null,
            ContentFactory: null,
            Timeout: null,
            RetryTimes: 0,
            RetryDelay: null,
            RetryWhen: null,
            ThrowOnFailure: false))
    {
    }

    private PendingHttpRequest(RequestState state) => this.state = state;

    public PendingHttpRequest BaseUrl(string baseUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        return new(state with { BaseUrl = baseUrl });
    }

    public PendingHttpRequest WithToken(string token, string type = "Bearer")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        return WithHeader("Authorization", $"{type} {token}");
    }

    public PendingHttpRequest WithBasicAuth(string username, string password)
    {
        ArgumentNullException.ThrowIfNull(username);
        ArgumentNullException.ThrowIfNull(password);
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
        return WithToken(encoded, "Basic");
    }

    public PendingHttpRequest WithHeader(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        return new(state with { Headers = state.Headers.SetItem(name, value) });
    }

    public PendingHttpRequest WithHeaders(IEnumerable<KeyValuePair<string, string>> headers)
    {
        ArgumentNullException.ThrowIfNull(headers);
        var builder = state.Headers.ToBuilder();
        foreach (var (name, value) in headers)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(value);
            builder[name] = value;
        }

        return new(state with { Headers = builder.ToImmutable() });
    }

    public PendingHttpRequest Accept(string mediaType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType);
        return WithHeader("Accept", mediaType);
    }

    public PendingHttpRequest AcceptJson() => Accept("application/json");

    public PendingHttpRequest AcceptToon() => Accept("text/toon");

    public PendingHttpRequest AsJson() => new(state with { BodyFormat = RequestBodyFormat.Json, RawBody = null, ContentFactory = null });

    public PendingHttpRequest AsToon() => new(state with { BodyFormat = RequestBodyFormat.Toon, RawBody = null, ContentFactory = null });

    public PendingHttpRequest AsForm() => new(state with { BodyFormat = RequestBodyFormat.Form, RawBody = null, ContentFactory = null });

    public PendingHttpRequest WithBody(string content, string mediaType)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType);
        return new(state with { RawBody = (content, mediaType), ContentFactory = null });
    }

    public PendingHttpRequest WithContent(Func<HttpContent> contentFactory)
    {
        ArgumentNullException.ThrowIfNull(contentFactory);
        return new(state with { ContentFactory = contentFactory, RawBody = null });
    }

    public PendingHttpRequest WithQuery(string key, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new(state with { Query = state.Query.Add(new KeyValuePair<string, string?>(key, value)) });
    }

    public PendingHttpRequest WithQuery(IEnumerable<KeyValuePair<string, string?>> parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var builder = state.Query.ToBuilder();
        foreach (var pair in parameters)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pair.Key);
            builder.Add(pair);
        }

        return new(state with { Query = builder.ToImmutable() });
    }

    public PendingHttpRequest Timeout(TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        return new(state with { Timeout = timeout });
    }

    public PendingHttpRequest Retry(int times, TimeSpan? delay = null, Func<HttpClientResponse?, Exception?, bool>? when = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(times);
        if (delay is { } explicitDelay)
            ArgumentOutOfRangeException.ThrowIfLessThan(explicitDelay, TimeSpan.Zero);
        return new(state with { RetryTimes = times, RetryDelay = delay, RetryWhen = when });
    }

    public PendingHttpRequest Throw() => new(state with { ThrowOnFailure = true });

    public Task<HttpClientResponse> GetAsync(string url, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Get, url, null, cancellationToken);

    public Task<HttpClientResponse> PostAsync(string url, object? body = null, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, url, body, cancellationToken);

    public Task<HttpClientResponse> PutAsync(string url, object? body = null, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Put, url, body, cancellationToken);

    public Task<HttpClientResponse> PatchAsync(string url, object? body = null, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Patch, url, body, cancellationToken);

    public Task<HttpClientResponse> DeleteAsync(string url, object? body = null, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, url, body, cancellationToken);

    public async Task<HttpClientResponse> SendAsync(HttpMethod method, string url, object? body = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(url);
        if (string.IsNullOrWhiteSpace(url) && string.IsNullOrWhiteSpace(state.BaseUrl))
            throw new ArgumentException("A request URL is required when no base URL is configured.", nameof(url));
        cancellationToken.ThrowIfCancellationRequested();

        var uri = HttpRequestBuilder.BuildUri(state.BaseUrl, url, state.Query);
        var preparedContent = await HttpRequestBuilder.PrepareContentFactoryAsync(
            body, state.BodyFormat, state.RawBody, state.ContentFactory, state.JsonOptions, state.RetryTimes > 0, cancellationToken).ConfigureAwait(false);
        var client = state.ClientFactory(state.ClientName);

        for (var attempt = 0; ; attempt++)
        {
            var canRetry = attempt < state.RetryTimes && !cancellationToken.IsCancellationRequested;
            try
            {
                var response = await ExecuteAttemptAsync(client, method, uri, preparedContent, cancellationToken).ConfigureAwait(false);
                if (canRetry && ShouldRetry(response, null, cancellationToken))
                {
                    await DelayAsync(response, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                return state.ThrowOnFailure ? response.Throw() : response;
            }
            catch (Exception error) when (canRetry && ShouldRetry(null, error, cancellationToken))
            {
                await DelayAsync(null, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<HttpClientResponse> ExecuteAttemptAsync(
        HttpClient client,
        HttpMethod method,
        Uri uri,
        Func<HttpContent?>? preparedContent,
        CancellationToken cancellationToken)
    {
        using var request = HttpRequestBuilder.BuildMessage(method, uri, state.Headers, preparedContent);
        using var timeoutSource = state.Timeout is { } limit ? new CancellationTokenSource(limit, state.Time) : null;
        using var linked = timeoutSource is not null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token)
            : null;
        var attemptToken = linked?.Token ?? cancellationToken;

        try
        {
            using var message = await client.SendAsync(request, attemptToken).ConfigureAwait(false);
            return await HttpClientResponse.FromAsync(message, request, state.JsonOptions, attemptToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (timeoutSource?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            if (error is TaskCanceledException)
                throw;
            throw new TaskCanceledException($"The HTTP request timed out after {state.Timeout}.", error);
        }
    }

    private bool ShouldRetry(HttpClientResponse? response, Exception? exception, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return false;
        return state.RetryWhen is not null
            ? state.RetryWhen(response, exception)
            : HttpRequestBuilder.ShouldRetryDefault(response, exception, cancellationToken);
    }

    private async Task DelayAsync(HttpClientResponse? response, CancellationToken cancellationToken)
    {
        var delay = HttpRequestBuilder.ResolveRetryDelay(response, state.RetryDelay, state.Time);
        if (delay > TimeSpan.Zero)
            await Task.Delay(delay, state.Time, cancellationToken).ConfigureAwait(false);
    }

    private sealed record RequestState(
        Func<string?, HttpClient> ClientFactory,
        JsonSerializerOptions JsonOptions,
        TimeProvider Time,
        string? ClientName,
        string? BaseUrl,
        ImmutableDictionary<string, string> Headers,
        ImmutableArray<KeyValuePair<string, string?>> Query,
        RequestBodyFormat BodyFormat,
        (string Content, string MediaType)? RawBody,
        Func<HttpContent>? ContentFactory,
        TimeSpan? Timeout,
        int RetryTimes,
        TimeSpan? RetryDelay,
        Func<HttpClientResponse?, Exception?, bool>? RetryWhen,
        bool ThrowOnFailure);
}
