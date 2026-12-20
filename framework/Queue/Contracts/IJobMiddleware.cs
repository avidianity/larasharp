namespace Larasharp.Framework.Queue.Contracts;

/// <summary>Wraps one attempt of a job, like Laravel job middleware.</summary>
public interface IJobMiddleware
{
    /// <summary>Runs the attempt, or releases it through <paramref name="context"/> instead.</summary>
    /// <param name="context">The attempt context.</param>
    /// <param name="proceed">Runs the rest of the pipeline.</param>
    /// <returns>A task that completes when the attempt is done.</returns>
    Task HandleAsync(JobContext context, Func<Task> proceed);
}
