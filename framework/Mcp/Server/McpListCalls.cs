using ModelContextProtocol.Protocol;

namespace Larasharp.Framework.Mcp.Server;

/// <summary>Answers <c>*/list</c> requests with the entries the caller may use.</summary>
internal static class McpListCalls
{
    public static Task<ListToolsResult> ToolsAsync(McpInvocation call, ListToolsRequestParams? page, CancellationToken cancellationToken) =>
        AnswerAsync(
            call,
            "tools/list",
            call.Server.Tools.All,
            page,
            (items, next) => new ListToolsResult { Tools = [.. items.Select(entry => call.Catalog.Tools[entry.Key])], NextCursor = next },
            cancellationToken);

    public static Task<ListPromptsResult> PromptsAsync(McpInvocation call, ListPromptsRequestParams? page, CancellationToken cancellationToken) =>
        AnswerAsync(
            call,
            "prompts/list",
            call.Server.Prompts.All,
            page,
            (items, next) => new ListPromptsResult { Prompts = [.. items.Select(entry => call.Catalog.Prompts[entry.Key])], NextCursor = next },
            cancellationToken);

    public static Task<ListResourcesResult> ResourcesAsync(McpInvocation call, ListResourcesRequestParams? page, CancellationToken cancellationToken) =>
        AnswerAsync(
            call,
            "resources/list",
            Entries(call, templates: false),
            page,
            (items, next) => new ListResourcesResult { Resources = [.. items.Select(Describe)], NextCursor = next },
            cancellationToken);

    public static Task<ListResourceTemplatesResult> TemplatesAsync(
        McpInvocation call, ListResourceTemplatesRequestParams? page, CancellationToken cancellationToken) =>
        AnswerAsync(
            call,
            "resources/templates/list",
            Entries(call, templates: true),
            page,
            (items, next) => new ListResourceTemplatesResult { ResourceTemplates = [.. items.Select(DescribeTemplate)], NextCursor = next },
            cancellationToken);

    /// <summary>Answers a list request with one page of the entries the caller may see.</summary>
    private static Task<TResult> AnswerAsync<TAttribute, TResult>(
        McpInvocation call,
        string method,
        IEnumerable<McpEntry<TAttribute>> entries,
        PaginatedRequestParams? page,
        Func<List<McpEntry<TAttribute>>, string?, TResult> build,
        CancellationToken cancellationToken)
        where TAttribute : McpPrimitiveAttribute =>
        McpOperation.RunAsync(call, method, () => null, async () =>
        {
            var (items, next) = await PageAsync(entries, page, call, cancellationToken).ConfigureAwait(false);
            return build(items, next);
        }, cancellationToken);

    /// <summary>Returns one page of the entries the caller may see, and the cursor of the next page.</summary>
    private static async Task<(List<McpEntry<TAttribute>> Items, string? Next)> PageAsync<TAttribute>(
        IEnumerable<McpEntry<TAttribute>> entries, PaginatedRequestParams? page, McpInvocation call, CancellationToken cancellationToken)
        where TAttribute : McpPrimitiveAttribute
    {
        var after = McpCursor.Decode(page?.Cursor);
        var request = call.Request();
        var items = new List<McpEntry<TAttribute>>();
        foreach (var entry in entries.Where(entry => after is null || string.CompareOrdinal(entry.Key, after) > 0))
        {
            if (!await McpAccess.AllowsAsync(entry.Resolve(call.Services), entry.Attribute, call, request, cancellationToken).ConfigureAwait(false))
                continue;
            if (items.Count == call.Server.PageSize)
                return (items, McpCursor.Encode(items[^1].Key));
            items.Add(entry);
        }

        return (items, null);
    }

    private static IEnumerable<McpEntry<McpResourceAttribute>> Entries(McpInvocation call, bool templates) =>
        call.Catalog.Templates
            .Where(template => template.IsTemplate == templates)
            .Select(template => template.Entry)
            .OrderBy(entry => entry.Key, StringComparer.Ordinal);

    private static Resource Describe(McpEntry<McpResourceAttribute> entry) => new()
    {
        Uri = entry.Key,
        Name = entry.Attribute.Name,
        Title = entry.Attribute.Title,
        Description = entry.Attribute.Description,
        MimeType = entry.Attribute.MimeType,
    };

    private static ResourceTemplate DescribeTemplate(McpEntry<McpResourceAttribute> entry) => new()
    {
        UriTemplate = entry.Key,
        Name = entry.Attribute.Name,
        Title = entry.Attribute.Title,
        Description = entry.Attribute.Description,
        MimeType = entry.Attribute.MimeType,
    };
}
