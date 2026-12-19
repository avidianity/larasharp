namespace Larasharp.Framework.Queue.Batches;

/// <summary>A batch to dispatch, with jobs dispatched as its callbacks.</summary>
/// <param name="Name">The batch name.</param>
/// <param name="Jobs">The jobs.</param>
public sealed record BatchDispatch(string Name, IReadOnlyList<Job> Jobs)
{
    /// <summary>Gets the job dispatched when every job succeeded.</summary>
    public Job? Then { get; init; }

    /// <summary>Gets the job dispatched on the first failure.</summary>
    public Job? Catch { get; init; }

    /// <summary>Gets the job dispatched when every job has run once.</summary>
    public Job? Finally { get; init; }

    /// <summary>Gets a value indicating whether failures leave the batch running.</summary>
    public bool AllowFailures { get; init; }
}
