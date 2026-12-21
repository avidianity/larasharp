using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Queue.Middleware;

/// <summary>Conditionally skips a job attempt without releasing or failing it, like Laravel's <c>Skip</c>.</summary>
public sealed class Skip : IJobMiddleware
{
    private readonly Func<JobContext, bool> shouldSkip;

    private Skip(Func<JobContext, bool> shouldSkip) => this.shouldSkip = shouldSkip;

    /// <summary>Skips the job when <paramref name="condition"/> is true.</summary>
    /// <param name="condition">True to skip.</param>
    /// <returns>The middleware.</returns>
    public static Skip When(bool condition) => new(_ => condition);

    /// <summary>Skips the job when <paramref name="predicate"/> returns true.</summary>
    /// <param name="predicate">The predicate evaluated per attempt.</param>
    /// <returns>The middleware.</returns>
    public static Skip When(Func<JobContext, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return new Skip(predicate);
    }

    /// <summary>Skips the job unless <paramref name="condition"/> is true.</summary>
    /// <param name="condition">False to skip.</param>
    /// <returns>The middleware.</returns>
    public static Skip Unless(bool condition) => new(_ => !condition);

    /// <summary>Skips the job unless <paramref name="predicate"/> returns true.</summary>
    /// <param name="predicate">The predicate evaluated per attempt.</param>
    /// <returns>The middleware.</returns>
    public static Skip Unless(Func<JobContext, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return new Skip(context => !predicate(context));
    }

    /// <inheritdoc />
    public Task HandleAsync(JobContext context, Func<Task> proceed)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(proceed);
        return shouldSkip(context) ? Task.CompletedTask : proceed();
    }
}
