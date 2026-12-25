using System.Diagnostics;
using System.Net;
using System.Text;
using Yarp.ReverseProxy.Forwarder;

namespace Larasharp.Framework.Tenancy.Router;

/// <summary>The connections to the cells. It passes answers on as they are, and sends every request at most once.</summary>
internal sealed class CellClient : IDisposable
{
    internal HttpMessageInvoker Invoker { get; } = new(new CellRequests(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(2),
        // The name of a cell can get another address.
        PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        ActivityHeadersPropagator = new ReverseProxyPropagator(DistributedContextPropagator.Current),
        RequestHeaderEncodingSelector = static (name, request) => EncodingOf(name, request),
    }));

    public void Dispose() => Invoker.Dispose();

    /// <summary>
    /// Runs for each header whenever the handler writes a request to a connection.
    /// The handler writes a request without a body again when a used connection closes before the answer, and no setting prevents that.
    /// The cell can have worked on the first one, so the second writing of the header that every request has fails.
    /// The header of a proxy keeps the letters that it came with, and HTTP/2 has only lowercase names.
    /// </summary>
    private static Encoding EncodingOf(string name, HttpRequestMessage request) =>
        !name.Equals(CellTransformer.Scheme, StringComparison.OrdinalIgnoreCase) || request.Options.TryAdd(nameof(CellClient), null)
            ? Encoding.UTF8
            : throw new HttpRequestException("The cell closed the connection before it answered.");
}
