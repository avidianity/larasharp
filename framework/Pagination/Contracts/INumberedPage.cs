namespace Larasharp.Framework.Pagination.Contracts;

/// <summary>Common contract implemented by numbered offset and simple pages.</summary>
public interface INumberedPage<out T> : IPage<T>
{
    /// <summary>Gets the 1-based current page number.</summary>
    int CurrentPage { get; }
}
