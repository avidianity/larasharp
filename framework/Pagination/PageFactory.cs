using Larasharp.Framework.Http;
using System.Text.Json.Serialization.Metadata;

namespace Larasharp.Framework.Pagination;

/// <summary>Builds cursor and offset pages.</summary>
public static class PageFactory
{
    /// <summary>
    /// Builds a page from up to <c>PerPage + 1</c> rows fetched in query order:
    /// ascending after the cursor key, or descending before it.
    /// The extra row only tells whether another page exists.
    /// </summary>
    public static Page<T> From<T, TKey>(IReadOnlyList<T> fetched, Func<T, TKey> key, PageQuery query) =>
        BuildCursorPage(fetched, key, query, typeInfo: null);

    /// <summary>Builds a cursor page using source-generated JSON metadata for AOT-safe cursor encoding.</summary>
    public static Page<T> From<T, TKey>(IReadOnlyList<T> fetched, Func<T, TKey> key, PageQuery query, JsonTypeInfo<TKey> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return BuildCursorPage(fetched, key, query, typeInfo);
    }

    /// <summary>Pages an in-memory sequence that is ordered ascending by a unique key.</summary>
    public static Page<T> Of<T, TKey>(IEnumerable<T> ordered, Func<T, TKey> key, PageQuery query, MessageCatalog messages)
        where TKey : IComparable<TKey> =>
        Of(ordered, key, query, messages, comparer: null);

    /// <summary>Pages an in-memory sequence that is ordered ascending by a unique key using the given comparer.</summary>
    public static Page<T> Of<T, TKey>(IEnumerable<T> ordered, Func<T, TKey> key, PageQuery query, MessageCatalog messages, IComparer<TKey>? comparer) =>
        SliceOrdered(ordered, key, query, messages, typeInfo: null, comparer);

    /// <summary>Pages an in-memory sequence using source-generated JSON metadata for AOT-safe cursors.</summary>
    public static Page<T> Of<T, TKey>(
        IEnumerable<T> ordered,
        Func<T, TKey> key,
        PageQuery query,
        MessageCatalog messages,
        JsonTypeInfo<TKey> typeInfo,
        IComparer<TKey>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return SliceOrdered(ordered, key, query, messages, typeInfo, comparer);
    }

    /// <summary>Builds an offset page from a pre-sliced page of items and the total matching row count.</summary>
    public static OffsetPage<T> OffsetFrom<T>(IReadOnlyList<T> items, long total, OffsetPageQuery query)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentOutOfRangeException.ThrowIfNegative(total);
        ArgumentNullException.ThrowIfNull(query);
        var lastPage = total == 0 ? 1 : (int)Math.Min(int.MaxValue, (total + query.PerPage - 1) / query.PerPage);
        long? from = items.Count > 0 ? query.Offset + 1 : null;
        long? to = items.Count > 0 ? query.Offset + items.Count : null;
        return new OffsetPage<T>(items, new OffsetPaginationMeta(query.Page, query.PerPage, total, lastPage, from, to));
    }

    /// <summary>Builds an offset page from an in-memory sequence.</summary>
    public static OffsetPage<T> OffsetOf<T>(IEnumerable<T> items, OffsetPageQuery query)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(query);
        var materialized = items as IReadOnlyList<T> ?? [.. items];
        var slice = query.Offset >= materialized.Count
            ? []
            : materialized.Skip((int)query.Offset).Take(query.PerPage).ToList();
        return OffsetFrom(slice, materialized.Count, query);
    }

    private static Page<T> BuildCursorPage<T, TKey>(IReadOnlyList<T> fetched, Func<T, TKey> key, PageQuery query, JsonTypeInfo<TKey>? typeInfo)
    {
        ArgumentNullException.ThrowIfNull(fetched);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(query);
        var more = fetched.Count > query.PerPage;
        var rows = fetched.Take(query.PerPage).ToList();
        if (query.IsBackward)
            rows.Reverse();
        if (rows.Count == 0)
            return new Page<T>(rows, new PaginationMeta(query.PerPage, null, null));

        var hasNext = query.IsBackward || more;
        var hasPrev = query.IsBackward ? more : query.HasCursor;
        var next = hasNext ? CursorCodec.Encode(key(rows[^1]), backward: false, typeInfo) : null;
        var prev = hasPrev ? CursorCodec.Encode(key(rows[0]), backward: true, typeInfo) : null;
        return new Page<T>(rows, new PaginationMeta(query.PerPage, next, prev));
    }

    private static Page<T> SliceOrdered<T, TKey>(
        IEnumerable<T> ordered, Func<T, TKey> key, PageQuery query, MessageCatalog messages, JsonTypeInfo<TKey>? typeInfo, IComparer<TKey>? comparer)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(messages);
        if (!query.HasCursor)
            return BuildCursorPage(ordered.Take(query.PerPage + 1).ToList(), key, query, typeInfo);

        var active = comparer ?? (typeof(TKey) == typeof(string) ? (IComparer<TKey>)StringComparer.Ordinal : Comparer<TKey>.Default);
        var cursor = typeInfo is not null ? query.GetKey(messages, typeInfo)! : query.GetKey<TKey>(messages)!;
        var fetched = query.IsBackward
            ? ordered.Where(row => active.Compare(key(row), cursor) < 0).Reverse().Take(query.PerPage + 1)
            : ordered.Where(row => active.Compare(key(row), cursor) > 0).Take(query.PerPage + 1);
        return BuildCursorPage(fetched.ToList(), key, query, typeInfo);
    }
}
