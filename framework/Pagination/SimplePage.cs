using Larasharp.Framework.Pagination.Contracts;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Pagination;

/// <summary>A simple offset-paginated list response without a total count: records under <c>data</c> and paging facts under <c>meta</c>.</summary>
public sealed record SimplePage<T>(IReadOnlyList<T> Data, SimplePaginationMeta Meta) : INumberedPage<T>
{
    int INumberedPage<T>.CurrentPage => Meta.Page;

    bool IPage<T>.OnFirstPage => Meta.Page <= 1;

    /// <summary>Gets a value indicating whether this page contains no rows.</summary>
    [JsonIgnore]
    public bool IsEmpty => Data.Count == 0;

    /// <summary>Gets a value indicating whether another page follows this one.</summary>
    [JsonIgnore]
    public bool HasMore => Meta.HasMore;

    PaginationLinks IPage<T>.Links(string path) => PaginationLinks.ForSimple(path, Meta.Page, Meta.HasMore);

    /// <summary>Projects each item on this page while keeping the pagination metadata.</summary>
    public SimplePage<TOut> Map<TOut>(Func<T, TOut> transform) =>
        new(PageFactory.MapItems(Data, transform), Meta);
}
