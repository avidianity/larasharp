namespace Larasharp.Framework.Queue.Contracts;

/// <summary>Optional capability for failed job stores that can insert only when no entry with the same ID exists.</summary>
public interface IConditionalFailedJobStore : IFailedJobStore
{
    /// <summary>Stores a failed job only when no entry with the same ID already exists.</summary>
    /// <param name="job">The failure.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>True when this call stored the entry; false when an entry with the same ID already existed.</returns>
    Task<bool> TryLogAsync(FailedJob job, CancellationToken cancellationToken);
}
