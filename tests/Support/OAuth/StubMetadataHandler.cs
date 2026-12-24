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

    /// <summary>Gets or sets work that runs before each answer, such as a wait that never ends.</summary>
    internal Func<Uri, CancellationToken, Task>? BeforeAnswer { get; set; }

    internal int Requests => Volatile.Read(ref requests);

    /// <summary>Accepts requests for the matching URLs and never answers them.</summary>
    internal void Hang(Func<Uri, bool> matches) =>
        BeforeAnswer = (url, stop) => matches(url) ? Task.Delay(Timeout.Infinite, stop) : Task.CompletedTask;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref requests);
        if (BeforeAnswer is not null)
            await BeforeAnswer(request.RequestUri!, cancellationToken).ConfigureAwait(false);
        if (!Documents.TryGetValue(request.RequestUri!.AbsoluteUri, out var document))
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        var response = new HttpResponseMessage(Status) { Content = new StringContent(document, Encoding.UTF8, MediaType) };
        if (CacheControl is not null)
            response.Headers.TryAddWithoutValidation("Cache-Control", CacheControl);
        return response;
    }
}
