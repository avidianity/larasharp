namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>A counter value and the end of its window.</summary>
/// <param name="Value">The count.</param>
/// <param name="ResetAt">When the window ends.</param>
public sealed record AtomicCount(long Value, DateTimeOffset ResetAt);
