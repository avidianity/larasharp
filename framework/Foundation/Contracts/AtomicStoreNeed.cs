namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>How far the lock store must reach, and why.</summary>
/// <param name="Reason">What needs it, as the subject of a sentence: <c>The queue connection 'orders'</c>.</param>
/// <param name="Reach">Who must see the same locks.</param>
public sealed record AtomicStoreNeed(string Reason, StoreReach Reach);
