using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Answers <c>resources/read</c> requests.</summary>
internal static class McpResourceCalls
{
    // Protocol versions are dates, so they sort as text.
    private const string FirstVersionWithoutNotFoundCode = "2026-07-28";

    /// <summary>Reads the most specific matching resource the caller may use. The others stay invisible.</summary>
    public static Task<ReadResourceResult> ReadAsync(McpInvocation call, ReadResourceRequestParams parameters, CancellationToken cancellationToken)
    {
        var matches = Matches(call, parameters.Uri).ToArray();
        var primitive = matches.FirstOrDefault().Entry?.Attribute.Name;
        return McpOperation.RunAsync(call, "resources/read", () => primitive, async () =>
        {
            foreach (var (entry, variables) in matches)
            {
                var request = call.Request(variables);
                var resource = (McpResource)entry.Resolve(call.Services);
                if (!await McpAccess.AllowsAsync(resource, entry.Attribute, call, request, cancellationToken).ConfigureAwait(false))
                    continue;
                primitive = entry.Attribute.Name;
                return await ContentAsync(call, resource, primitive, request, cancellationToken).ConfigureAwait(false) is { } content
                    ? new ReadResourceResult { Contents = [content.ToProtocol(parameters.Uri, entry.Attribute.MimeType)] }
                    : throw Missing(call);
            }

            throw Missing(call);
        }, cancellationToken);
    }

    /// <summary>Finds the resources for a URI, the most specific one first.</summary>
    public static IEnumerable<(McpEntry<McpResourceAttribute> Entry, IReadOnlyDictionary<string, string> Variables)> Matches(McpInvocation call, string uri)
    {
        foreach (var template in call.Catalog.Templates)
        {
            if (template.Match(uri) is { } variables)
                yield return (template.Entry, variables);
        }
    }

    private static async Task<McpContent?> ContentAsync(
        McpInvocation call, McpResource resource, string name, McpRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await resource.ReadAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not McpException && !cancellationToken.IsCancellationRequested)
        {
            var failure = await McpFailure.FromAsync(error, call, name, cancellationToken).ConfigureAwait(false);
            if (failure.Status == StatusCodes.Status404NotFound)
                return null;
            throw failure.ToProtocol();
        }
    }

    private static McpProtocolException Missing(McpInvocation call) => new(
        "Resource not found.",
        string.CompareOrdinal(call.ProtocolVersion, FirstVersionWithoutNotFoundCode) >= 0 ? McpErrorCode.InvalidParams : McpErrorCode.ResourceNotFound);
}
