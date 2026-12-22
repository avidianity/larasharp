namespace Larasharp.Framework.Pagination;

/// <summary>The paging metadata for a simple offset-paginated list response without a total count.</summary>
public sealed record SimplePaginationMeta(int Page, int PerPage, long? From, long? To, bool HasMore);
