using Larasharp.Framework.Queue.Contracts;
namespace Larasharp.Framework.Queue.Middleware;

/// <summary>
/// After repeated exceptions, releases the job until the window ends instead of running it,
/// like Laravel's <c>ThrottlesExceptions</c>.
/// </summary>
/// <param name="key">The throttle key.</param>
/// <param name="maxExceptions">The exceptions allowed per window.</param>
/// <param name="window">The window length.</param>
public sealed class ThrottlesExceptions(string key, int maxExceptions, TimeSpan window) : IJobMiddleware
{
    /// <summary>Gets the delay before a job that threw is retried.</summary>
    public TimeSpan RetryAfter { get; init; } = TimeSpan.Zero;

    /// <inheritdoc />
    public async Task HandleAsync(JobContext context, Func<Task> proceed)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(proceed);
        var atomics = context.Runtime.Atomics;
        var counter = $"throttle:{key}";
        if (await atomics.GetAsync(counter, context.CancellationToken).ConfigureAwait(false) >= maxExceptions)
        {
            context.Release(window);
            return;
        }
        try
        {
            await proceed().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await atomics.IncrementAsync(counter, window, CancellationToken.None).ConfigureAwait(false);
            context.Release(RetryAfter);
            return;
        }
        if (context.FailedWith is null && context.ReleaseDelay is null)
            await atomics.ForgetAsync(counter, CancellationToken.None).ConfigureAwait(false);
    }
}
