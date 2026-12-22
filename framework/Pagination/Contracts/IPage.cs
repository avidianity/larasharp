namespace Larasharp.Framework.Pagination.Contracts;

/// <summary>Common contract implemented by cursor, offset, and simple pages.</summary>
public interface IPage<out T>
{
    /// <summary>Gets the items on this page.</summary>
    IReadOnlyList<T> Data { get; }

    /// <summary>Gets a value indicating whether another page follows this one.</summary>
    bool HasMore { get; }

    /// <summary>Gets a value indicating whether this page contains no rows.</summary>
    bool IsEmpty { get; }

    /// <summary>Gets a value indicating whether this is the first page.</summary>
    bool OnFirstPage { get; }

    /// <summary>Creates a navigation URL builder for this page at the given path.</summary>
    PaginationLinks Links(string path);
}
