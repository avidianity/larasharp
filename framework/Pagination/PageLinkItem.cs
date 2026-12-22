using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Pagination;

/// <summary>A single entry in a rendered pagination link bar.</summary>
[SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "Pagination link URLs are relative or absolute strings for HTTP and JSON responses.")]
[SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "Pagination link URLs are relative or absolute strings for HTTP and JSON responses.")]
public sealed record PageLinkItem(string Label, string? Url, int? Page, bool Active);
