using System.IO.Pipelines;
using System.Net;

namespace Larasharp.Framework.Tenancy.Router;

/// <summary>
/// Sends each piece of a body when it arrives.
/// The handler otherwise keeps small pieces, and a slow client would hold the router long after the cell has ended the request.
/// </summary>
internal sealed class PromptContent : HttpContent
{
    private readonly HttpContent body;

    internal PromptContent(HttpContent body)
    {
        this.body = body;
        foreach (var (name, values) in body.Headers.NonValidated)
            Headers.TryAddWithoutValidation(name, values);
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        // This writer sends every piece at once, and leaves the connection open for its owner.
        var prompt = PipeWriter.Create(stream, new StreamPipeWriterOptions(leaveOpen: true)).AsStream();
        await using var lifetime = prompt.ConfigureAwait(false);
        await body.CopyToAsync(prompt, context, cancellationToken).ConfigureAwait(false);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            body.Dispose();
        base.Dispose(disposing);
    }
}
