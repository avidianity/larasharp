using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Answers <c>resources/read</c> requests.</summary>
internal static class McpResourceCalls
{
    // Protocol versions are dates, so they sort as text.
    private const string FirstVersionWithoutNotFoundCode = "2026-07-28";

    public static Task<ReadResourceResult> ReadAsync(McpInvocation call, ReadResourceRequestParams parameters, CancellationToken cancellationToken)
    {
        var (entry, variables) = Find(call, parameters.Uri);
        return McpOperation.RunAsync(call, "resources/read", entry?.Attribute.Name, async () =>
            entry is not null && await ContentAsync(call, entry, variables!, cancellationToken).ConfigureAwait(false) is { } content
                ? new ReadResourceResult { Contents = [content.ToProtocol(parameters.Uri, entry.Attribute.MimeType)] }
                : throw Missing(call), cancellationToken);
    }

    /// <summary>Finds the resource for a URI. Exact URIs win over templates.</summary>
    public static (McpEntry<McpResourceAttribute>? Entry, IReadOnlyDictionary<string, string>? Variables) Find(McpInvocation call, string uri)
    {
        foreach (var template in call.Catalog.Templates)
        {
            if (template.Match(uri) is { } variables)
                return (template.Entry, variables);
        }

        return (null, null);
    }

    private static async Task<McpContent?> ContentAsync(
        McpInvocation call, McpEntry<McpResourceAttribute> entry, IReadOnlyDictionary<string, string> variables, CancellationToken cancellationToken)
    {
        try
        {
            var request = call.Request(variables);
            var resource = (McpResource)entry.Resolve(call.Services);
            return await McpAccess.AllowsAsync(resource, entry.Attribute, call, request, cancellationToken).ConfigureAwait(false)
                ? await resource.ReadAsync(request, cancellationToken).ConfigureAwait(false)
                : null;
        }
        catch (Exception error) when (error is not McpException && !cancellationToken.IsCancellationRequested)
        {
            var failure = await McpFailure.FromAsync(error, call, entry.Attribute.Name, cancellationToken).ConfigureAwait(false);
            if (failure.Status == StatusCodes.Status404NotFound)
                return null;
            throw failure.ToProtocol();
        }
    }

    private static McpProtocolException Missing(McpInvocation call) => new(
        "Resource not found.",
        string.CompareOrdinal(call.ProtocolVersion, FirstVersionWithoutNotFoundCode) >= 0 ? McpErrorCode.InvalidParams : McpErrorCode.ResourceNotFound);
}
