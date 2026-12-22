using Larasharp.Framework.Http.ContentNegotiation;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Larasharp.Framework.Http.Client;

internal static class HttpRequestBuilder
{
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(60);

    public static Uri BuildUri(string? baseUrl, string url, IReadOnlyList<KeyValuePair<string, string?>> query)
    {
        var combined = CombineUrl(baseUrl, url);
        var withQuery = AppendQuery(combined, query);
        return new Uri(withQuery, UriKind.RelativeOrAbsolute);
    }

    public static async Task<Func<HttpContent?>?> PrepareContentFactoryAsync(
        object? body,
        RequestBodyFormat format,
        (string Content, string MediaType)? rawBody,
        Func<HttpContent>? explicitFactory,
        JsonSerializerOptions jsonOptions,
        bool bufferForRetry,
        CancellationToken cancellationToken)
    {
        if (body is HttpContent httpContent)
        {
            return bufferForRetry
                ? await SnapshotContentAsync(httpContent, cancellationToken).ConfigureAwait(false)
                : () => httpContent;
        }

        if (body is not null)
            return format switch
            {
                RequestBodyFormat.Form => PrepareFormFactory(body),
                RequestBodyFormat.Toon => PrepareToonFactory(body, jsonOptions),
                _ => PrepareJsonFactory(body, jsonOptions),
            };

        if (explicitFactory is not null)
            return explicitFactory;

        if (rawBody is { } raw)
            return () => new StringContent(raw.Content, Encoding.UTF8, MediaTypeHeaderValue.Parse(raw.MediaType));

        return null;
    }

    public static HttpRequestMessage BuildMessage(
        HttpMethod method,
        Uri uri,
        IReadOnlyDictionary<string, string> headers,
        Func<HttpContent?>? contentFactory)
    {
        var message = new HttpRequestMessage(method, uri);
        if (contentFactory is not null)
            message.Content = contentFactory();

        foreach (var (name, value) in headers)
        {
            if (message.Headers.TryAddWithoutValidation(name, value) || message.Content is null)
                continue;

            ApplyContentHeader(message.Content.Headers, name, value);
        }

        return message;
    }

    private static void ApplyContentHeader(HttpContentHeaders headers, string name, string value)
    {
        headers.Remove(name);
        if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase)
            && MediaTypeHeaderValue.TryParse(value, out var mediaType))
        {
            headers.ContentType = mediaType;
            return;
        }

        headers.TryAddWithoutValidation(name, value);
    }

    public static bool ShouldRetryDefault(HttpClientResponse? response, Exception? exception, CancellationToken callerToken)
    {
        if (callerToken.IsCancellationRequested)
            return false;

        if (exception is not null)
            return exception is HttpRequestException or TaskCanceledException;

        return response is not null && (response.Status == 429 || response.Status >= 500);
    }

    public static TimeSpan ResolveRetryDelay(HttpClientResponse? response, TimeSpan? configuredDelay, TimeProvider? time = null)
    {
        if (response is { Status: 429 or 503 } && TryParseRetryAfter(response, time ?? TimeProvider.System, out var retryAfter))
            return retryAfter;

        if (configuredDelay is { } explicitDelay)
            return explicitDelay;

        return DefaultRetryDelay;
    }

    private static bool TryParseRetryAfter(HttpClientResponse response, TimeProvider time, out TimeSpan delay)
    {
        var header = response.Header("Retry-After");
        if (string.IsNullOrWhiteSpace(header)
            || !RetryConditionHeaderValue.TryParse(header.Trim(), out var condition))
        {
            delay = TimeSpan.Zero;
            return false;
        }

        TimeSpan candidate;
        if (condition.Delta is { } delta)
        {
            candidate = delta;
        }
        else if (condition.Date is { } retryAt)
        {
            candidate = retryAt - time.GetUtcNow();
        }
        else
        {
            delay = TimeSpan.Zero;
            return false;
        }

        if (candidate <= TimeSpan.Zero)
        {
            delay = TimeSpan.Zero;
            return true;
        }

        delay = candidate > MaxRetryAfter ? MaxRetryAfter : candidate;
        return true;
    }

    private static string CombineUrl(string? baseUrl, string url)
    {
        if (IsHttpAbsoluteUri(url))
            return url;

        if (string.IsNullOrWhiteSpace(baseUrl))
            return url;

        var trimmedBase = baseUrl.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(url))
            return trimmedBase;

        if (url.StartsWith('?', StringComparison.Ordinal))
            return trimmedBase + url;

        return trimmedBase + "/" + url.TrimStart('/');
    }

    private static bool IsHttpAbsoluteUri(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            || uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));

    private static string AppendQuery(string url, IReadOnlyList<KeyValuePair<string, string?>> query)
    {
        if (query.Count == 0)
            return url;

        var fragmentIndex = url.IndexOf('#', StringComparison.Ordinal);
        var withoutFragment = fragmentIndex >= 0 ? url[..fragmentIndex] : url;
        var fragment = fragmentIndex >= 0 ? url[fragmentIndex..] : string.Empty;

        var builder = new StringBuilder(withoutFragment);
        var hasQuery = withoutFragment.Contains('?', StringComparison.Ordinal);
        var endsWithSeparator = withoutFragment.EndsWith('?', StringComparison.Ordinal)
            || withoutFragment.EndsWith('&', StringComparison.Ordinal);

        foreach (var (key, value) in query)
        {
            if (value is null)
                continue;

            if (!hasQuery)
            {
                builder.Append('?');
                hasQuery = true;
            }
            else if (!endsWithSeparator)
            {
                builder.Append('&');
            }

            endsWithSeparator = false;
            builder.Append(Uri.EscapeDataString(key));
            builder.Append('=');
            builder.Append(Uri.EscapeDataString(value));
        }

        builder.Append(fragment);
        return builder.ToString();
    }

    private static Func<HttpContent?> PrepareJsonFactory(object body, JsonSerializerOptions jsonOptions)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body, body.GetType(), jsonOptions);
        return () =>
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return content;
        };
    }

    private static Func<HttpContent?> PrepareToonFactory(object body, JsonSerializerOptions jsonOptions)
    {
        var bytes = Encoding.UTF8.GetBytes(ToonCodec.Encode(body, jsonOptions));
        return () =>
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(MediaTypes.Toon) { CharSet = "utf-8" };
            return content;
        };
    }

    private static Func<HttpContent?> PrepareFormFactory(object body)
    {
        if (body is not IEnumerable<KeyValuePair<string, string?>> pairs)
            throw new ArgumentException("Form requests require key-value pairs.", nameof(body));

        var snapshot = pairs.ToArray();
        return () => new FormUrlEncodedContent(snapshot);
    }

    private static async Task<Func<HttpContent?>> SnapshotContentAsync(HttpContent source, CancellationToken cancellationToken)
    {
        var bytes = await source.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var headers = source.Headers.Select(header => new KeyValuePair<string, string[]>(header.Key, [.. header.Value])).ToArray();
        return () =>
        {
            var copy = new ByteArrayContent(bytes);
            foreach (var (key, values) in headers)
                copy.Headers.TryAddWithoutValidation(key, values);
            return copy;
        };
    }
}
