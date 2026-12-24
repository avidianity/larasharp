using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Tests.Feature.Mcp;

/// <summary>Sends requests to two servers in turn, like a load balancer without sticky sessions.</summary>
[SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The base handler disposes it.")]
internal sealed class AlternatingHandler(Uri first, Uri second) : DelegatingHandler(new SocketsHttpHandler())
{
    private readonly int[] counts = new int[2];
    private int next;

    public IReadOnlyList<int> Counts => counts;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var index = Interlocked.Increment(ref next) % 2;
        Interlocked.Increment(ref counts[index]);
        request.RequestUri = new Uri(index == 0 ? first : second, request.RequestUri!.PathAndQuery);
        return base.SendAsync(request, cancellationToken);
    }
}
