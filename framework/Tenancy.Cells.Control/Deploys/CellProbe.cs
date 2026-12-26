using System.Net;

namespace Larasharp.Framework.Tenancy.Deploys;

/// <summary>Sends one request to the address of a cell, in the same way as a router.</summary>
internal static class CellProbe
{
    /// <summary>The application sends its version with each answer. It can give the header another name or value, so only the version of a known cell means something.</summary>
    private const string VersionHeader = "Larasharp-Version";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>Explains why the address does not lead to the new version, or returns null. Any answer of the application is right, also 404, because the request names no tenant.</summary>
    /// <param name="url">The address.</param>
    /// <param name="otherVersions">The other versions that cells have now. One of them answers when the address is the old one, or that of another cell.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    internal static async Task<string?> FindProblemAsync(string url, IReadOnlyCollection<string> otherVersions, CancellationToken cancellationToken)
    {
        using var handler = new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false };
        using var http = new HttpClient(handler);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Limit);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (response.Headers.TryGetValues(VersionHeader, out var versions))
                return versions.First() is var found && otherVersions.Contains(found, StringComparer.Ordinal) ? $"The address {url} answers with version {found}." : null;
            return response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout
                ? $"The address {url} answers with {(int)response.StatusCode}, and not from the application."
                : null;
        }
        catch (Exception error) when (error is HttpRequestException || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return $"The address {url} does not answer.";
        }
    }
}
