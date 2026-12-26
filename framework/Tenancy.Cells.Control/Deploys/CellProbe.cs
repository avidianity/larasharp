using Larasharp.Framework.Tenancy.Central;

namespace Larasharp.Framework.Tenancy.Deploys;

/// <summary>What the address of a cell answered to one request.</summary>
/// <param name="Problem">Why the address does not lead to the new version, or null.</param>
/// <param name="HasVersion">Whether the answer named a version. An application can remove the header.</param>
internal sealed record CellProbe(string? Problem, bool HasVersion)
{
    private const string VersionHeader = "Larasharp-Version";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>Sends one request in the same way as a router. It names no tenant, so an answer such as 404 is right.</summary>
    internal static async Task<CellProbe> SendAsync(string url, string version, CancellationToken cancellationToken)
    {
        using var handler = new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false };
        using var http = new HttpClient(handler);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Limit);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            var found = response.Headers.TryGetValues(VersionHeader, out var versions) ? versions.First() : null;
            var problem = found is not null && found != version ? $"The address {url} answers with version {CellText.Clean(found)}, and not with version {version}."
                : (int)response.StatusCode >= 500 ? $"The address {url} answers with status {(int)response.StatusCode}."
                : null;
            return new CellProbe(problem, found is not null);
        }
        catch (Exception error) when (error is HttpRequestException || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return new CellProbe($"The address {url} does not answer.", HasVersion: false);
        }
    }
}
