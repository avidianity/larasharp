namespace Larasharp.Framework.Pagination;

/// <summary>The paging facts of a list response.</summary>
internal sealed record PaginationMeta(int PerPage, string? NextCursor, string? PrevCursor);
