namespace Larasharp.Framework.Tenancy.Router;

/// <summary>Sends bodies without a delay, and refuses a request without the header that keeps <see cref="CellClient"/> from sending it twice.</summary>
internal sealed class CellRequests(HttpMessageHandler connections) : DelegatingHandler(connections)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!request.Headers.NonValidated.Contains(CellTransformer.Scheme))
            throw new InvalidOperationException($"A request to a cell needs the header '{CellTransformer.Scheme}'.");
        if (request.Content is { Headers.ContentLength: not 0 } body)
            request.Content = new PromptContent(body);
        return base.SendAsync(request, cancellationToken);
    }
}
