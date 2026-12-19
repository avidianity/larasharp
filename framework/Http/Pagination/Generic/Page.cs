namespace Larasharp.Platform.Http.Pagination.Generic;

/// <summary>A list response: the records under <c>data</c> and the paging facts under <c>meta</c>.</summary>
internal sealed record Page<T>(IReadOnlyList<T> Data, PageMeta Meta);
