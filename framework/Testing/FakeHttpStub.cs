using System.Net;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Testing;

internal static class FakeHttpStub
{
    public static async Task<RecordedHttpRequest> RecordAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var combined = request.Content is null
            ? request.Headers
            : request.Headers.Concat(request.Content.Headers);
        var headers = combined
            .GroupBy(header => header.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.SelectMany(header => header.Value).ToArray(),
                StringComparer.OrdinalIgnoreCase);

        var contentType = request.Content?.Headers.ContentType?.MediaType;
        var body = request.Content is not null
            ? await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)
            : string.Empty;

        return new RecordedHttpRequest(request.Method, request.RequestUri, headers, contentType, body);
    }

    public static Func<HttpResponseMessage> Snapshot(HttpResponseMessage response)
    {
        var status = response.StatusCode;
        var reason = response.ReasonPhrase;
        var version = response.Version;
        var headers = response.Headers.Select(header => new KeyValuePair<string, string[]>(header.Key, [.. header.Value])).ToArray();

        byte[]? bytes = null;
        KeyValuePair<string, string[]>[] contentHeaders = [];
        if (response.Content is not null)
        {
            using var buffer = new MemoryStream();
            response.Content.CopyTo(buffer, context: null, CancellationToken.None);
            bytes = buffer.ToArray();
            contentHeaders = response.Content.Headers
                .Select(header => new KeyValuePair<string, string[]>(header.Key, [.. header.Value]))
                .ToArray();
        }

        return () => Materialize(status, reason, version, headers, bytes, contentHeaders);
    }

    public static bool Matches(string pattern, Uri? uri)
    {
        if (uri is null)
            return false;

        var candidates = Candidates(uri, pattern.Contains("://", StringComparison.Ordinal));
        if (!pattern.Contains('*', StringComparison.Ordinal))
            return candidates.Any(candidate => string.Equals(candidate, pattern, StringComparison.OrdinalIgnoreCase));

        var regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal) + "$";
        return candidates.Any(candidate => Regex.IsMatch(candidate, regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
    }

    private static string[] Candidates(Uri uri, bool hasScheme)
    {
        if (!uri.IsAbsoluteUri)
            return [uri.ToString()];
        if (hasScheme)
            return [uri.AbsoluteUri];
        return [uri.AbsoluteUri, uri.Authority + uri.PathAndQuery, uri.PathAndQuery, uri.AbsolutePath];
    }

    private static HttpResponseMessage Materialize(
        HttpStatusCode status,
        string? reason,
        Version version,
        KeyValuePair<string, string[]>[] headers,
        byte[]? bytes,
        KeyValuePair<string, string[]>[] contentHeaders)
    {
        var copy = new HttpResponseMessage(status)
        {
            ReasonPhrase = reason,
            Version = version,
        };
        foreach (var (key, values) in headers)
            copy.Headers.TryAddWithoutValidation(key, values);

        if (bytes is not null)
        {
            copy.Content = new ByteArrayContent(bytes);
            foreach (var (key, values) in contentHeaders)
                copy.Content.Headers.TryAddWithoutValidation(key, values);
        }

        return copy;
    }
}
