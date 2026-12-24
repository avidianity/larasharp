using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace Larasharp.Tests.Support.OAuth;

/// <summary>Serves client metadata documents from memory and counts the downloads.</summary>
internal sealed class StubMetadataHandler : HttpMessageHandler
{
    private int requests;

    internal ConcurrentDictionary<string, string> Documents { get; } = new(StringComparer.Ordinal);

    internal string MediaType { get; set; } = "application/json";

    internal string? CacheControl { get; set; }

    internal HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

    internal int Requests => Volatile.Read(ref requests);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref requests);
        if (!Documents.TryGetValue(request.RequestUri!.AbsoluteUri, out var document))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        var response = new HttpResponseMessage(Status) { Content = new StringContent(document, Encoding.UTF8, MediaType) };
        if (CacheControl is not null)
            response.Headers.TryAddWithoutValidation("Cache-Control", CacheControl);
        return Task.FromResult(response);
    }
}
