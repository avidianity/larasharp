using Larasharp.Framework.Pagination.Contracts;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Pagination;

/// <summary>An offset-paginated list response: records under <c>data</c> and totals under <c>meta</c>.</summary>
public sealed record OffsetPage<T>(IReadOnlyList<T> Data, OffsetPaginationMeta Meta) : INumberedPage<T>
{
    /// <summary>Gets a value indicating whether another page follows this one.</summary>
    [JsonIgnore]
    public bool HasMore => Meta.HasMore;

    /// <summary>Gets a value indicating whether this page contains no rows.</summary>
    [JsonIgnore]
    public bool IsEmpty => Data.Count == 0;

    bool IPage<T>.OnFirstPage => Meta.Page <= 1;

    int INumberedPage<T>.CurrentPage => Meta.Page;

    PaginationLinks IPage<T>.Links(string path) => PaginationLinks.ForOffset(path, Meta.Page, Meta.LastPage, Meta.HasMore);

    /// <summary>Projects each item on this page while keeping the pagination metadata.</summary>
    public OffsetPage<TOut> Map<TOut>(Func<T, TOut> transform) =>
        new(PageFactory.MapItems(Data, transform), Meta);
}
