using Larasharp.Framework.Pagination.Contracts;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Pagination;

/// <summary>A list response: the records under <c>data</c> and the paging facts under <c>meta</c>.</summary>
public sealed record Page<T>(IReadOnlyList<T> Data, PaginationMeta Meta) : IPage<T>
{
    /// <summary>Gets a value indicating whether another page follows this one.</summary>
    [JsonIgnore]
    public bool HasMore => Meta.NextCursor is not null;

    /// <summary>Gets a value indicating whether this page contains no rows.</summary>
    [JsonIgnore]
    public bool IsEmpty => Data.Count == 0;

    bool IPage<T>.OnFirstPage => Meta.PrevCursor is null;

    PaginationLinks IPage<T>.Links(string path) => PaginationLinks.ForCursor(path, Meta.NextCursor, Meta.PrevCursor);

    /// <summary>Projects each item on this page while keeping the pagination metadata.</summary>
    public Page<TOut> Map<TOut>(Func<T, TOut> transform) =>
        new(PageFactory.MapItems(Data, transform), Meta);
}
