namespace Larasharp.Framework.Http.ContentNegotiation;

/// <summary>
/// Buffers JSON responses up to a fixed limit for TOON transcoding, and streams non-JSON or oversized responses directly through.
/// </summary>
internal sealed class NegotiationBufferStream(Stream downstream, HttpResponse response, int maxBytes)
    : BoundedBufferStream(downstream, maxBytes)
{
    internal bool HasBufferedJson => !Overflowed && Length > 0 && MediaTypes.IsJson(response.ContentType);

    protected override bool ShouldBypass => !MediaTypes.IsJson(response.ContentType);

    internal Task FlushUnconvertedAsync(CancellationToken cancellationToken) =>
        FlushBufferedAsync(cancellationToken);
}
