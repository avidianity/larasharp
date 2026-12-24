using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace Larasharp.Framework.OAuth.Clients;

/// <summary>Downloads client metadata documents with strict limits and keeps the results in a bounded cache.</summary>
internal sealed class ClientMetadataFetcher : IDisposable
{
    internal const int MaxBytes = 5 * 1024;
    internal const int MaxEntries = 500;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DefaultFreshness = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FailureFreshness = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxFreshness = TimeSpan.FromHours(24);

    private readonly Dictionary<string, (OAuthClient? Client, DateTimeOffset ExpiresAt)> cache = new(StringComparer.Ordinal);
    private readonly Lock gate = new();
    private readonly DownloadSlots downloads = new(perCallerAndHost: 2, perCaller: 8, perHost: 8, total: 32);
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
    /// <param name="url">The URL of the document.</param>
    /// <param name="caller">Who asks, as the rate limits identify it.</param>
    /// <param name="cancellationToken">A token to cancel the request.</param>
    internal async Task<OAuthClient?> FetchAsync(string url, string caller, CancellationToken cancellationToken)
    {
        if (TryCached(url, out var cached))
            return cached;
        var address = new Uri(url);
        return await downloads.RunAsync(
            caller, address.Host, Timeout, () => DownloadOnceAsync(url, address, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Uses the result of a request that finished while this one waited for its slot.</summary>
    private async Task<OAuthClient?> DownloadOnceAsync(string url, Uri address, CancellationToken cancellationToken)
    {
        if (TryCached(url, out var cached))
            return cached;
        var (client, freshness) = await DownloadAsync(url, address, cancellationToken).ConfigureAwait(false);
        return Store(url, client, client is null ? FailureFreshness : freshness);
    }

    private async Task<(OAuthClient? Client, TimeSpan Freshness)> DownloadAsync(string url, Uri address, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(address, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || !IsJson(response.Content.Headers.ContentType?.MediaType))
                return default;
            var body = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            return (ClientMetadataDocument.Parse(url, body), Freshness(response));
        }
        catch (Exception error) when (error is HttpRequestException or IOException
            || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return default;
        }
    }

    public void Dispose() => http.Dispose();

    /// <summary>Finds a fresh result. A null client means that a recent download failed.</summary>
    private bool TryCached(string url, out OAuthClient? client)
    {
        lock (gate)
        {
            var isFresh = cache.TryGetValue(url, out var entry) && entry.ExpiresAt > time.GetUtcNow();
            client = isFresh ? entry.Client : null;
            return isFresh;
        }
    }

    /// <summary>Remembers a result and returns the one to use. A failure never replaces a fresh success of another download.</summary>
    private OAuthClient? Store(string url, OAuthClient? client, TimeSpan freshness)
    {
        lock (gate)
        {
            if (client is null && TryCached(url, out var earlier) && earlier is not null)
                return earlier;
            cache.Remove(url);
            if (freshness <= TimeSpan.Zero)
                return client;
            if (cache.Count >= MaxEntries)
                cache.Remove(cache.MinBy(entry => entry.Value.ExpiresAt).Key);
            cache[url] = (client, time.GetUtcNow() + freshness);
            return client;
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
