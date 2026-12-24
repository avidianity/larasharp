using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace Larasharp.Framework.OAuth.Clients;

/// <summary>Downloads client metadata documents with strict limits and keeps valid ones in a bounded cache.</summary>
internal sealed class ClientMetadataFetcher : IDisposable
{
    internal const int MaxBytes = 5 * 1024;
    internal const int MaxEntries = 500;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DefaultFreshness = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxFreshness = TimeSpan.FromHours(24);

    private readonly Dictionary<string, (OAuthClient Client, DateTimeOffset ExpiresAt)> cache = new(StringComparer.Ordinal);
    private readonly Lock gate = new();
    private readonly SemaphoreSlim downloads = new(8);
    private readonly HttpClient http;
    private readonly TimeProvider time;

    internal ClientMetadataFetcher(HttpMessageHandler handler, TimeProvider time)
    {
        http = new HttpClient(handler) { Timeout = Timeout, MaxResponseContentBufferSize = MaxBytes };
        this.time = time;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "HttpClient disposes the handler that it receives.")]
    internal static ClientMetadataFetcher Create(TimeProvider time) =>
        new(new PublicConnector(Dns.GetHostAddressesAsync).CreateHandler(), time);

    /// <summary>Returns the client that the URL describes, or null when the document is unreachable or invalid.</summary>
    internal async Task<OAuthClient?> FetchAsync(string url, CancellationToken cancellationToken)
    {
        if (Cached(url) is { } cached)
            return cached;
        if (!await downloads.WaitAsync(Timeout, cancellationToken).ConfigureAwait(false))
            return null;
        try
        {
            using var response = await http.GetAsync(new Uri(url), cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || !IsJson(response.Content.Headers.ContentType?.MediaType))
                return null;
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            if (ClientMetadataDocument.Parse(url, body) is not { } client)
                return null;
            Store(url, client, Freshness(response));
            return client;
        }
        catch (Exception error) when (error is HttpRequestException or IOException
            || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
        finally
        {
            downloads.Release();
        }
    }

    public void Dispose()
    {
        http.Dispose();
        downloads.Dispose();
    }

    private OAuthClient? Cached(string url)
    {
        lock (gate)
            return cache.TryGetValue(url, out var entry) && entry.ExpiresAt > time.GetUtcNow() ? entry.Client : null;
    }

    private void Store(string url, OAuthClient client, TimeSpan freshness)
    {
        lock (gate)
        {
            cache.Remove(url);
            if (freshness <= TimeSpan.Zero)
                return;
            if (cache.Count >= MaxEntries)
                cache.Remove(cache.MinBy(entry => entry.Value.ExpiresAt).Key);
            cache[url] = (client, time.GetUtcNow() + freshness);
        }
    }

    private static bool IsJson(string? mediaType) =>
        mediaType is not null
        && (mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || (mediaType.StartsWith("application/", StringComparison.OrdinalIgnoreCase)
                && mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase)));

    private static TimeSpan Freshness(HttpResponseMessage response)
    {
        var control = response.Headers.CacheControl;
        if (control is { NoStore: true } or { NoCache: true })
            return TimeSpan.Zero;
        var freshness = control?.MaxAge is { } maxAge ? maxAge - (response.Headers.Age ?? TimeSpan.Zero) : DefaultFreshness;
        return freshness < MaxFreshness ? freshness : MaxFreshness;
    }
}
