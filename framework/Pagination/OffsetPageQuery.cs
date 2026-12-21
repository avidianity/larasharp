using Larasharp.Framework.Http;
using Microsoft.Extensions.Primitives;

namespace Larasharp.Framework.Pagination;

/// <summary>
/// The <c>page</c> and <c>per_page</c> query parameters for offset pagination.
/// Invalid values fail with 422 before the handler runs.
/// </summary>
[Microsoft.AspNetCore.Mvc.ModelBinder(typeof(OffsetPageQueryBinder))]
public sealed class OffsetPageQuery
{
    public const int DefaultPage = 1;
    public const string PageField = "page";
    public const string PageKey = "http-validation.Page";

    private OffsetPageQuery(int page, int perPage)
    {
        Page = page;
        PerPage = perPage;
    }

    /// <summary>Gets the 1-based page number.</summary>
    public int Page { get; }

    /// <summary>Gets the page size, between 1 and <see cref="PageQuery.MaxPerPage"/>.</summary>
    public int PerPage { get; }

    /// <summary>Gets the 0-based row offset for SQL <c>OFFSET</c> queries.</summary>
    public long Offset => (long)(Page - 1) * PerPage;

    /// <summary>Creates an <see cref="OffsetPageQuery"/> programmatically without an HTTP request.</summary>
    public static OffsetPageQuery Create(int page = DefaultPage, int perPage = PageQuery.DefaultPerPage)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        PageQuery.ValidatePerPage(perPage);
        return new OffsetPageQuery(page, perPage);
    }

    internal static OffsetPageQuery Parse(HttpContext context) =>
        PageQuery.ParseQuery(context, static (query, messages, errors, perPage) =>
            new OffsetPageQuery(ParsePage(query[PageField], messages, errors), perPage));

    private static int ParsePage(StringValues values, MessageCatalog messages, Dictionary<string, string[]> errors)
    {
        if (PageQuery.TryParseRange(values, DefaultPage, int.MaxValue, out var page))
            return page;
        errors[PageField] = [messages.Format(PageKey, ("Min", 1))];
        return DefaultPage;
    }
}
