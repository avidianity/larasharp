namespace Larasharp.Platform.Http.Pagination;

/// <summary>The paging facts of a list response.</summary>
internal sealed record PageMeta(int PerPage, string? NextCursor, string? PrevCursor);
