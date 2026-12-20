namespace Larasharp.Framework.Queue.Batches;

/// <summary>Counts and transitions after a batch update.</summary>
/// <param name="Pending">The jobs not yet succeeded.</param>
/// <param name="Failed">The jobs that failed.</param>
/// <param name="FirstFailure">True when failed jobs transitioned from 0 to 1.</param>
/// <param name="NewlyFinished">True when <c>finished_at</c> transitioned from null to non-null.</param>
/// <param name="NewlyCompleted">True when pending jobs transitioned to 0 with no failures.</param>
internal sealed record BatchCounts(
    int Pending,
    int Failed,
    bool FirstFailure = false,
    bool NewlyFinished = false,
    bool NewlyCompleted = false);
