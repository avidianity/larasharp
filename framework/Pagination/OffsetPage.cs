using System.Text.Json.Serialization;

namespace Larasharp.Framework.Pagination;

/// <summary>An offset-paginated list response: records under <c>data</c> and totals under <c>meta</c>.</summary>
public sealed record OffsetPage<T>(IReadOnlyList<T> Data, OffsetPaginationMeta Meta)
{
    /// <summary>Gets a value indicating whether another page follows this one.</summary>
    [JsonIgnore]
    public bool HasMore => Meta.HasMore;

    /// <summary>Gets a value indicating whether this page contains no rows.</summary>
    [JsonIgnore]
    public bool IsEmpty => Data.Count == 0;

    /// <summary>Projects each item on this page while keeping the pagination metadata.</summary>
    public OffsetPage<TOut> Map<TOut>(Func<T, TOut> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        return new OffsetPage<TOut>([.. Data.Select(transform)], Meta);
    }
}
