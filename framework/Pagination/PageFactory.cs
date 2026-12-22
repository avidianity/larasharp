using Larasharp.Framework.Http;
using System.Text.Json.Serialization.Metadata;

namespace Larasharp.Framework.Pagination;

/// <summary>Builds cursor, offset, and simple pages.</summary>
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
        SliceOrdered(ordered, key, query, messages, typeInfo: null, comparer, descending: false);

    /// <summary>Pages an in-memory sequence using source-generated JSON metadata for AOT-safe cursors.</summary>
    public static Page<T> Of<T, TKey>(
        IEnumerable<T> ordered,
        Func<T, TKey> key,
        PageQuery query,
        MessageCatalog messages,
        JsonTypeInfo<TKey> typeInfo,
        IComparer<TKey>? comparer = null) =>
        SliceTyped(ordered, key, query, messages, typeInfo, comparer, descending: false);

    /// <summary>Pages an in-memory sequence that is ordered descending by a unique key.</summary>
    public static Page<T> OfDescending<T, TKey>(
        IEnumerable<T> ordered,
        Func<T, TKey> key,
        PageQuery query,
        MessageCatalog messages,
        IComparer<TKey>? comparer = null) =>
        SliceOrdered(ordered, key, query, messages, typeInfo: null, comparer, descending: true);

    /// <summary>Pages a descending in-memory sequence using source-generated JSON metadata for AOT-safe cursors.</summary>
    public static Page<T> OfDescending<T, TKey>(
        IEnumerable<T> ordered,
        Func<T, TKey> key,
        PageQuery query,
        MessageCatalog messages,
        JsonTypeInfo<TKey> typeInfo,
        IComparer<TKey>? comparer = null) =>
        SliceTyped(ordered, key, query, messages, typeInfo, comparer, descending: true);

    /// <summary>Builds an offset page from a pre-sliced page of items and the total matching row count.</summary>
    public static OffsetPage<T> OffsetFrom<T>(IReadOnlyList<T> items, long total, OffsetPageQuery query)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentOutOfRangeException.ThrowIfNegative(total);
        ArgumentNullException.ThrowIfNull(query);
        var lastPage = total == 0 ? 1 : (int)Math.Min(int.MaxValue, ((total - 1) / query.PerPage) + 1);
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

    /// <summary>
    /// Builds a simple offset page from up to <c>PerPage + 1</c> fetched rows without a total count query.
    /// The extra row only indicates whether another page follows.
    /// </summary>
    public static SimplePage<T> SimpleFrom<T>(IReadOnlyList<T> fetched, OffsetPageQuery query)
    {
        ArgumentNullException.ThrowIfNull(fetched);
        ArgumentNullException.ThrowIfNull(query);
        var hasMore = fetched.Count > query.PerPage;
        var rows = fetched.Take(query.PerPage).ToList();
        long? from = rows.Count > 0 ? query.Offset + 1 : null;
        long? to = rows.Count > 0 ? query.Offset + rows.Count : null;
        return new SimplePage<T>(rows, new SimplePaginationMeta(query.Page, query.PerPage, from, to, hasMore));
    }

    /// <summary>Builds a simple offset page from an in-memory sequence without counting the full sequence.</summary>
    public static SimplePage<T> SimpleOf<T>(IEnumerable<T> items, OffsetPageQuery query)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(query);
        var fetched = TakeWindow(items, query.Offset, query.PerPage + 1);
        return SimpleFrom(fetched, query);
    }

    internal static List<TOut> MapItems<T, TOut>(IReadOnlyList<T> items, Func<T, TOut> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        return [.. items.Select(transform)];
    }

    internal static async Task<IReadOnlyList<TOut>> ProjectAsync<T, TOut>(
        IReadOnlyList<T> items,
        Func<T, CancellationToken, ValueTask<TOut>> transform,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transform);
        var projected = new List<TOut>(items.Count);
        foreach (var item in items)
            projected.Add(await transform(item, cancellationToken).ConfigureAwait(false));
        return projected;
    }

    private static List<T> TakeWindow<T>(IEnumerable<T> items, long offset, int count)
    {
        if (items is IReadOnlyList<T> list)
        {
            if (offset >= list.Count)
                return [];
            var end = (int)Math.Min(list.Count, offset + count);
            var slice = new List<T>(end - (int)offset);
            for (var index = (int)offset; index < end; index++)
                slice.Add(list[index]);
            return slice;
        }

        var result = new List<T>(count);
        long seen = 0;
        foreach (var item in items)
        {
            if (seen++ < offset)
                continue;
            result.Add(item);
            if (result.Count == count)
                break;
        }
        return result;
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

    private static Page<T> SliceTyped<T, TKey>(
        IEnumerable<T> ordered,
        Func<T, TKey> key,
        PageQuery query,
        MessageCatalog messages,
        JsonTypeInfo<TKey> typeInfo,
        IComparer<TKey>? comparer,
        bool descending)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return SliceOrdered(ordered, key, query, messages, typeInfo, comparer, descending);
    }

    private static Page<T> SliceOrdered<T, TKey>(
        IEnumerable<T> ordered,
        Func<T, TKey> key,
        PageQuery query,
        MessageCatalog messages,
        JsonTypeInfo<TKey>? typeInfo,
        IComparer<TKey>? comparer,
        bool descending)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(messages);
        if (!query.HasCursor)
            return BuildCursorPage(ordered.Take(query.PerPage + 1).ToList(), key, query, typeInfo);

        var active = comparer ?? (typeof(TKey) == typeof(string) ? (IComparer<TKey>)StringComparer.Ordinal : Comparer<TKey>.Default);
        var cursor = typeInfo is not null ? query.GetKey(messages, typeInfo)! : query.GetKey<TKey>(messages)!;
        int CompareToCursor(T row) => descending ? active.Compare(cursor, key(row)) : active.Compare(key(row), cursor);
        var fetched = query.IsBackward
            ? ordered.Where(row => CompareToCursor(row) < 0).Reverse().Take(query.PerPage + 1)
            : ordered.Where(row => CompareToCursor(row) > 0).Take(query.PerPage + 1);
        return BuildCursorPage(fetched.ToList(), key, query, typeInfo);
    }
}
