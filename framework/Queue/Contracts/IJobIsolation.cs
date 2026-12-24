using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Queue.Contracts;

/// <summary>Restores the isolation scope of a stored job before the job gets its services.</summary>
public interface IJobIsolation
{
    /// <summary>Runs one attempt of a job inside the isolation scope that dispatched it.</summary>
    /// <param name="scope">The value of <see cref="IIsolationScope.Current"/> at the dispatch, or null when none was active.</param>
    /// <param name="attempt">Runs the job, or handles the refusal. Call it once.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes with the attempt.</returns>
    Task RunAsync(string? scope, Func<JobAdmission, Task> attempt, CancellationToken cancellationToken);
}
