namespace Larasharp.Framework.Queue.Batches;

/// <summary>
/// Batch callbacks. Laravel stores closures; here each callback is a job dispatched to the batch's connection.
/// </summary>
public sealed record BatchOptions
{
    /// <summary>Gets a value indicating whether a failure leaves the batch running.</summary>
    public bool AllowFailures { get; init; }

    /// <summary>Gets the connection for the callbacks.</summary>
    public string? Connection { get; init; }

    /// <summary>Gets the job dispatched when every job succeeded.</summary>
    public JobPayload? Then { get; init; }

    /// <summary>Gets the job dispatched on the first failure.</summary>
    public JobPayload? Catch { get; init; }

    /// <summary>Gets the job dispatched when every job has run once.</summary>
    public JobPayload? Finally { get; init; }
}
