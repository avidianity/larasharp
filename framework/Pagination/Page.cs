using System.Text.Json.Serialization;

namespace Larasharp.Framework.Pagination;

/// <summary>A list response: the records under <c>data</c> and the paging facts under <c>meta</c>.</summary>
public sealed record Page<T>(IReadOnlyList<T> Data, PaginationMeta Meta)
{
    /// <summary>Gets a value indicating whether another page follows this one.</summary>
    [JsonIgnore]
    public bool HasMore => Meta.NextCursor is not null;

    /// <summary>Gets a value indicating whether this page contains no rows.</summary>
    [JsonIgnore]
    public bool IsEmpty => Data.Count == 0;

    /// <summary>Projects each item on this page while keeping the pagination metadata.</summary>
    public Page<TOut> Map<TOut>(Func<T, TOut> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        return new Page<TOut>([.. Data.Select(transform)], Meta);
    }
}
