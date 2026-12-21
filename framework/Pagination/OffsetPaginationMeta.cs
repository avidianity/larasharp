namespace Larasharp.Framework.Pagination;

/// <summary>The paging metadata for an offset-paginated list response.</summary>
public sealed record OffsetPaginationMeta(int Page, int PerPage, long Total, int LastPage, long? From, long? To)
{
    /// <summary>Gets a value indicating whether another page follows this one.</summary>
    public bool HasMore => Page < LastPage;
}
