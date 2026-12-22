using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Pagination;

/// <summary>Immutable builder for pagination navigation URLs, query parameters, fragments, and page link windows.</summary>
[SuppressMessage("Design", "CA1055:URI-like return values should not be strings", Justification = "Pagination URLs are relative or absolute strings suitable for JSON responses and HTTP headers.")]
[SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "Pagination URLs are relative or absolute strings suitable for JSON responses and HTTP headers.")]
public sealed class PaginationLinks
{
    public const int DefaultOnEachSide = 3;

    private readonly int? currentPage;
    private readonly int? lastPage;
    private readonly bool hasMore;
    private readonly string? nextCursor;
    private readonly string? prevCursor;
    private readonly IReadOnlyList<KeyValuePair<string, string>> query;
    private readonly string? fragment;
    private readonly int onEachSide;

    private PaginationLinks(
        string path,
        int? currentPage,
        int? lastPage,
        bool hasMore,
        string? nextCursor,
        string? prevCursor,
        IReadOnlyList<KeyValuePair<string, string>> query,
        string? fragment,
        int onEachSide)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
        this.currentPage = currentPage;
        this.lastPage = lastPage;
        this.hasMore = hasMore;
        this.nextCursor = nextCursor;
        this.prevCursor = prevCursor;
        this.query = query;
        this.fragment = fragment;
        this.onEachSide = onEachSide;
    }

    /// <summary>Gets the base path used to construct page URLs.</summary>
    public string Path { get; }

    /// <summary>Gets the URL for the first page, or <see langword="null"/> for cursor pagination.</summary>
    public string? FirstPageUrl => currentPage is not null ? Url(1) : null;

    /// <summary>Gets the URL for the last page, or <see langword="null"/> when the total page count is unknown.</summary>
    public string? LastPageUrl => lastPage is { } last ? Url(last) : null;

    /// <summary>Gets the URL for the previous page, or <see langword="null"/> when no previous page exists.</summary>
    public string? PreviousPageUrl =>
        currentPage is { } page
            ? (page > 1 ? Url(page - 1) : null)
            : (prevCursor is not null ? CursorUrl(prevCursor) : null);

    /// <summary>Gets the URL for the next page, or <see langword="null"/> when no next page exists.</summary>
    public string? NextPageUrl =>
        currentPage is { } page
            ? (hasMore && page < int.MaxValue ? Url(page + 1) : null)
            : (nextCursor is not null ? CursorUrl(nextCursor) : null);

    /// <summary>Returns a copy targeting a different base path.</summary>
    public PaginationLinks WithPath(string path) =>
        new(path, currentPage, lastPage, hasMore, nextCursor, prevCursor, query, fragment, onEachSide);

    /// <summary>Returns a copy with the given query parameter added or replaced, or removed when <paramref name="value"/> is <see langword="null"/>.</summary>
    public PaginationLinks Appends(string key, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var updated = query.Where(entry => !string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (value is not null)
            updated.Add(new KeyValuePair<string, string>(key, value));
        return new(Path, currentPage, lastPage, hasMore, nextCursor, prevCursor, updated, fragment, onEachSide);
    }

    /// <summary>Returns a copy with all given query parameters applied in order.</summary>
    public PaginationLinks Appends(IEnumerable<KeyValuePair<string, string?>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var current = this;
        foreach (var (key, value) in values)
            current = current.Appends(key, value);
        return current;
    }

    /// <summary>Returns a copy preserving all query string parameters from an HTTP request except <c>page</c> and <c>cursor</c>.</summary>
    public PaginationLinks WithQueryString(IQueryCollection requestQuery)
    {
        ArgumentNullException.ThrowIfNull(requestQuery);
        var preserved = new List<KeyValuePair<string, string>>();
        foreach (var pair in requestQuery)
        {
            if (IsNavigationField(pair.Key))
                continue;
            foreach (var value in pair.Value)
            {
                if (value is not null)
                    preserved.Add(new KeyValuePair<string, string>(pair.Key, value));
            }
        }
        return new(Path, currentPage, lastPage, hasMore, nextCursor, prevCursor, preserved, fragment, onEachSide);
    }

    /// <summary>Returns a copy with the URL fragment (without leading <c>#</c>), or clears it when <see langword="null"/> or empty.</summary>
    public PaginationLinks Fragment(string? value)
    {
        var normalized = string.IsNullOrEmpty(value) ? null : value.TrimStart('#');
        return new(Path, currentPage, lastPage, hasMore, nextCursor, prevCursor, query, normalized is { Length: > 0 } ? normalized : null, onEachSide);
    }

    /// <summary>Returns a copy with the number of page links shown on each side of the current page.</summary>
    public PaginationLinks OnEachSide(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        return new(Path, currentPage, lastPage, hasMore, nextCursor, prevCursor, query, fragment, count);
    }

    /// <summary>Builds the navigation URL for the given 1-based page number.</summary>
    public string Url(int page)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        return BuildUrl(OffsetPageQuery.PageField, page.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Builds the navigation URL for the given opaque cursor.</summary>
    public string CursorUrl(string cursor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cursor);
        return BuildUrl(PageQuery.CursorField, cursor);
    }

    /// <summary>Builds an ordered map of page numbers to URLs for the inclusive range <paramref name="start"/>..<paramref name="end"/>.</summary>
    public IReadOnlyDictionary<int, string> GetUrlRange(int start, int end)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(start, 1);
        if (end < start)
            throw new ArgumentOutOfRangeException(nameof(end), end, "End page must be greater than or equal to start page.");
        var capacity = (int)Math.Min((long)end - start + 1, 1024);
        var urls = new Dictionary<int, string>(capacity);
        for (long page = start; page <= end; page++)
            urls[(int)page] = Url((int)page);
        return urls;
    }

    /// <summary>Builds the ordered pagination link items including Previous, windowed page numbers, and Next.</summary>
    public IReadOnlyList<PageLinkItem> Elements()
    {
        var items = new List<PageLinkItem>
        {
            new("Previous", PreviousPageUrl, currentPage is > 1 ? currentPage - 1 : null, Active: false),
        };
        if (currentPage is { } page && lastPage is { } last)
            AppendNumberedLinks(items, page, last);
        items.Add(new("Next", NextPageUrl, currentPage is { } current && hasMore && current < int.MaxValue ? current + 1 : null, Active: false));
        return items;
    }

    internal static PaginationLinks ForCursor(string path, string? nextCursor, string? prevCursor) =>
        new(path, currentPage: null, lastPage: null, hasMore: nextCursor is not null, nextCursor, prevCursor, [], fragment: null, DefaultOnEachSide);

    internal static PaginationLinks ForOffset(string path, int page, int lastPage, bool hasMore) =>
        new(path, page, lastPage, hasMore, nextCursor: null, prevCursor: null, [], fragment: null, DefaultOnEachSide);

    internal static PaginationLinks ForSimple(string path, int page, bool hasMore) =>
        new(path, page, lastPage: null, hasMore, nextCursor: null, prevCursor: null, [], fragment: null, DefaultOnEachSide);

    internal static string RequestPath(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var combined = request.PathBase.Add(request.Path).Value;
        return string.IsNullOrEmpty(combined) ? "/" : combined;
    }

    private void AppendNumberedLinks(List<PageLinkItem> items, int page, int last)
    {
        var windowSpan = (long)onEachSide * 2;
        var fullThreshold = windowSpan + 6;
        if (last <= fullThreshold)
        {
            AddRange(items, 1, last, page);
            return;
        }
        if (page <= (long)onEachSide + 4)
        {
            AddRange(items, 1, (int)Math.Min(last, windowSpan + 4), page);
            AddEllipsis(items);
            AddRange(items, last - 1, last, page);
            return;
        }
        if (page >= (long)last - onEachSide - 3)
        {
            AddRange(items, 1, 2, page);
            AddEllipsis(items);
            AddRange(items, (int)Math.Max(1L, (long)last - windowSpan - 3), last, page);
            return;
        }
        AddRange(items, 1, 2, page);
        AddEllipsis(items);
        AddRange(items, (int)Math.Max(1L, (long)page - onEachSide), (int)Math.Min(last, (long)page + onEachSide), page);
        AddEllipsis(items);
        AddRange(items, last - 1, last, page);
    }

    private void AddRange(List<PageLinkItem> items, int start, int end, int activePage)
    {
        for (long number = start; number <= end; number++)
            items.Add(new(number.ToString(CultureInfo.InvariantCulture), Url((int)number), (int)number, number == activePage));
    }

    private static void AddEllipsis(List<PageLinkItem> items) =>
        items.Add(new("...", Url: null, Page: null, Active: false));

    private string BuildUrl(string navKey, string navValue)
    {
        var builder = new StringBuilder(Path);
        var separator = Path.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        foreach (var entry in query)
        {
            if (string.Equals(entry.Key, navKey, StringComparison.OrdinalIgnoreCase))
                continue;
            builder.Append(separator)
                .Append(Uri.EscapeDataString(entry.Key))
                .Append('=')
                .Append(Uri.EscapeDataString(entry.Value));
            separator = '&';
        }
        builder.Append(separator)
            .Append(Uri.EscapeDataString(navKey))
            .Append('=')
            .Append(Uri.EscapeDataString(navValue));
        if (fragment is not null)
            builder.Append('#').Append(fragment);
        return builder.ToString();
    }

    private static bool IsNavigationField(string key) =>
        string.Equals(key, OffsetPageQuery.PageField, StringComparison.OrdinalIgnoreCase)
        || string.Equals(key, PageQuery.CursorField, StringComparison.OrdinalIgnoreCase);
}
