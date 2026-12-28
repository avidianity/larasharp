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

    /// <summary>
    /// Changes the stored jobs of a scope from outside of that scope, unless the scope refuses changes at the moment.
    /// </summary>
    /// <returns>The refusal, or null when the change ran.</returns>
    async Task<Exception?> TryChangeAsync(string? scope, Func<Task> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        await change().ConfigureAwait(false);
        return null;
    }
}
