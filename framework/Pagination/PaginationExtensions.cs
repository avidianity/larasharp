using Larasharp.Framework.Pagination.Contracts;

namespace Larasharp.Framework.Pagination;

/// <summary>State helpers, async projections, and navigation link builders shared across cursor, offset, and simple pages.</summary>
public static class PaginationExtensions
{
    /// <summary>Returns the number of rows on this page.</summary>
    public static int Count<T>(this IPage<T> page) => Require(page).Data.Count;

    /// <summary>Returns <see langword="true"/> when this is the first page.</summary>
    public static bool OnFirstPage<T>(this IPage<T> page) => Require(page).OnFirstPage;

    /// <summary>Returns <see langword="true"/> when this is the last page.</summary>
    public static bool OnLastPage<T>(this IPage<T> page) => !Require(page).HasMore;

    /// <summary>Returns <see langword="true"/> when navigation links exist before or after this page.</summary>
    public static bool HasPages<T>(this IPage<T> page) => !Require(page).OnFirstPage || page.HasMore;

    /// <summary>Returns the previous 1-based page number, or <see langword="null"/> on the first page.</summary>
    public static int? PreviousPage<T>(this INumberedPage<T> page) => Require(page).CurrentPage > 1 ? page.CurrentPage - 1 : null;

    /// <summary>Returns the next 1-based page number, or <see langword="null"/> on the last page.</summary>
    public static int? NextPage<T>(this INumberedPage<T> page) => Require(page).HasMore ? page.CurrentPage + 1 : null;

    /// <summary>Creates a navigation URL builder for this page at the given path.</summary>
    public static PaginationLinks Links<T>(this IPage<T> page, string path) =>
        Require(page).Links(path);

    /// <summary>Creates a navigation URL builder for this page using the request path and query string.</summary>
    public static PaginationLinks Links<T>(this IPage<T> page, HttpRequest request) =>
        Require(page).Links(PaginationLinks.RequestPath(request)).WithQueryString(request.Query);

    /// <summary>Asynchronously projects each item on a cursor page while keeping pagination metadata.</summary>
    public static Task<Page<TOut>> MapAsync<T, TOut>(
        this Page<T> page,
        Func<T, CancellationToken, ValueTask<TOut>> transform,
        CancellationToken cancellationToken = default) =>
        ProjectToAsync(Require(page).Data, transform, items => new Page<TOut>(items, page.Meta), cancellationToken);

    /// <summary>Asynchronously projects each item on an offset page while keeping pagination metadata.</summary>
    public static Task<OffsetPage<TOut>> MapAsync<T, TOut>(
        this OffsetPage<T> page,
        Func<T, CancellationToken, ValueTask<TOut>> transform,
        CancellationToken cancellationToken = default) =>
        ProjectToAsync(Require(page).Data, transform, items => new OffsetPage<TOut>(items, page.Meta), cancellationToken);

    /// <summary>Asynchronously projects each item on a simple page while keeping pagination metadata.</summary>
    public static Task<SimplePage<TOut>> MapAsync<T, TOut>(
        this SimplePage<T> page,
        Func<T, CancellationToken, ValueTask<TOut>> transform,
        CancellationToken cancellationToken = default) =>
        ProjectToAsync(Require(page).Data, transform, items => new SimplePage<TOut>(items, page.Meta), cancellationToken);

    private static async Task<TPage> ProjectToAsync<T, TOut, TPage>(
        IReadOnlyList<T> items,
        Func<T, CancellationToken, ValueTask<TOut>> transform,
        Func<IReadOnlyList<TOut>, TPage> wrap,
        CancellationToken cancellationToken) =>
        wrap(await PageFactory.ProjectAsync(items, transform, cancellationToken).ConfigureAwait(false));

    private static T Require<T>(T value) where T : class
    {
        ArgumentNullException.ThrowIfNull(value);
        return value;
    }
}
