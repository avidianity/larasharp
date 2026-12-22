namespace Larasharp.Framework.Http.ContentNegotiation;

/// <summary>
/// Buffers JSON responses up to a fixed limit for TOON transcoding, and streams non-JSON or oversized responses directly through.
/// </summary>
internal sealed class NegotiationBufferStream(Stream downstream, HttpResponse response, int maxBytes) : Stream
{
    private MemoryStream? buffer;
    private bool passthrough;

    internal bool HasBufferedJson => !passthrough && buffer is { Length: > 0 } && MediaTypes.IsJson(response.ContentType);

    internal ReadOnlySpan<byte> BufferedSpan =>
        buffer is not null ? buffer.GetBuffer().AsSpan(0, (int)buffer.Length) : ReadOnlySpan<byte>.Empty;

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => buffer?.Length ?? 0;
    public override long Position
    {
        get => buffer?.Position ?? 0;
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
        if (ShouldPassthrough(0))
            downstream.Flush();
    }

    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        if (await EnsureModeAsync(0, cancellationToken).ConfigureAwait(false))
            await downstream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public override void Write(byte[] source, int offset, int count) => Write(source.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> source)
    {
        if (ShouldPassthrough(source.Length))
        {
            downstream.Write(source);
            return;
        }

        buffer!.Write(source);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> source, CancellationToken cancellationToken = default)
    {
        if (await EnsureModeAsync(source.Length, cancellationToken).ConfigureAwait(false))
        {
            await downstream.WriteAsync(source, cancellationToken).ConfigureAwait(false);
            return;
        }

        await buffer!.WriteAsync(source, cancellationToken).ConfigureAwait(false);
    }

    public override Task WriteAsync(byte[] source, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(source.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    internal Task FlushUnconvertedAsync(CancellationToken cancellationToken)
    {
        if (passthrough || buffer is not { Length: > 0 })
            return Task.CompletedTask;

        buffer.Position = 0;
        return buffer.CopyToAsync(downstream, cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            buffer?.Dispose();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (buffer is not null)
            await buffer.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    private bool ShouldPassthrough(int incomingBytes)
    {
        if (passthrough)
            return true;

        if (!MediaTypes.IsJson(response.ContentType) || (buffer?.Length ?? 0) + incomingBytes > maxBytes)
        {
            passthrough = true;
            if (buffer is { Length: > 0 })
            {
                downstream.Write(buffer.GetBuffer(), 0, (int)buffer.Length);
                buffer.SetLength(0);
            }
            return true;
        }

        buffer ??= new MemoryStream();
        return false;
    }

    private async ValueTask<bool> EnsureModeAsync(int incomingBytes, CancellationToken cancellationToken)
    {
        if (passthrough)
            return true;

        if (!MediaTypes.IsJson(response.ContentType) || (buffer?.Length ?? 0) + incomingBytes > maxBytes)
        {
            passthrough = true;
            if (buffer is { Length: > 0 })
            {
                await downstream.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), cancellationToken).ConfigureAwait(false);
                buffer.SetLength(0);
            }
            return true;
        }

        buffer ??= new MemoryStream();
        return false;
    }
}
