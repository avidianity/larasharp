using Larasharp.Framework.Http;

namespace Larasharp.Framework.Pagination;

/// <summary>Builds cursor pages from rows ordered by a unique key.</summary>
public static class PageFactory
{
    /// <summary>
    /// Builds a page from up to <c>PerPage + 1</c> rows fetched in query order:
    /// ascending after the cursor key, or descending before it.
    /// The extra row only tells whether another page exists.
    /// </summary>
    public static Page<T> From<T, TKey>(IReadOnlyList<T> fetched, Func<T, TKey> key, PageQuery query)
    {
        ArgumentNullException.ThrowIfNull(fetched);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(query);
        var more = fetched.Count > query.PerPage;
        var rows = fetched.Take(query.PerPage).ToList();
        if (query.IsBackward)
        {
            rows.Reverse();
        }

        if (rows.Count == 0)
        {
            return new Page<T>(rows, new PaginationMeta(query.PerPage, null, null));
        }

        var hasNext = query.IsBackward || more;
        var hasPrev = query.IsBackward ? more : query.HasCursor;
        var next = hasNext ? PageQuery.Encode(key(rows[^1]), backward: false) : null;
        var prev = hasPrev ? PageQuery.Encode(key(rows[0]), backward: true) : null;
        return new Page<T>(rows, new PaginationMeta(query.PerPage, next, prev));
    }

    /// <summary>Pages an in-memory sequence that is ordered ascending by a unique key.</summary>
    public static Page<T> Of<T, TKey>(IEnumerable<T> ordered, Func<T, TKey> key, PageQuery query, MessageCatalog messages)
        where TKey : IComparable<TKey> =>
        Of(ordered, key, query, messages, comparer: null);

    /// <summary>Pages an in-memory sequence that is ordered ascending by a unique key using the given comparer.</summary>
    public static Page<T> Of<T, TKey>(IEnumerable<T> ordered, Func<T, TKey> key, PageQuery query, MessageCatalog messages, IComparer<TKey>? comparer)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(messages);
        if (!query.HasCursor)
        {
            return From(ordered.Take(query.PerPage + 1).ToList(), key, query);
        }

        var active = comparer ?? (typeof(TKey) == typeof(string) ? (IComparer<TKey>)StringComparer.Ordinal : Comparer<TKey>.Default);
        var cursor = query.GetKey<TKey>(messages)!;
        var fetched = query.IsBackward
            ? ordered.Where(row => active.Compare(key(row), cursor) < 0).Reverse().Take(query.PerPage + 1)
            : ordered.Where(row => active.Compare(key(row), cursor) > 0).Take(query.PerPage + 1);
        return From(fetched.ToList(), key, query);
    }
}
