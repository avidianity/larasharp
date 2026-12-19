namespace Larasharp.Framework.Queue.Batches;

/// <summary>Counts after a batch update.</summary>
/// <param name="Pending">The jobs not yet succeeded.</param>
/// <param name="Failed">The jobs that failed.</param>
internal sealed record BatchCounts(int Pending, int Failed);
