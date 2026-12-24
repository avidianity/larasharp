using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Queue.Middleware;

/// <summary>Releases the job while another job with the same key runs, like Laravel's <c>WithoutOverlapping</c>.</summary>
public sealed class WithoutOverlapping : IJobMiddleware
{
    private readonly string key;
    private TimeSpan releaseAfter = TimeSpan.Zero;
    private TimeSpan expireAfter = TimeSpan.FromHours(1);
    private bool dontRelease;

    /// <summary>Initializes a new instance of the <see cref="WithoutOverlapping"/> class.</summary>
    /// <param name="key">The overlap key.</param>
    public WithoutOverlapping(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        this.key = key;
    }

    /// <summary>Configures the middleware to discard blocked attempts instead of releasing them.</summary>
    /// <returns>This middleware instance.</returns>
    public WithoutOverlapping DontRelease()
    {
        dontRelease = true;
        return this;
    }

    /// <summary>Gets the delay before a blocked job is retried.</summary>
    public TimeSpan ReleaseAfter
    {
        get => releaseAfter;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            releaseAfter = value;
        }
    }

    /// <summary>Gets how long the lock lasts if the worker dies.</summary>
    public TimeSpan ExpireAfter
    {
        get => expireAfter;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.FromMilliseconds(1));
            expireAfter = value;
        }
    }

    /// <inheritdoc />
    public async Task HandleAsync(JobContext context, Func<Task> proceed)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(proceed);
        var atomics = context.Runtime.Atomics;
        var lockKey = context.Runtime.Isolate($"overlap:{key}");
        var owner = $"{context.Payload.Id}:{context.Attempts}";
        if (!await atomics.LockAsync(lockKey, owner, ExpireAfter, context.CancellationToken).ConfigureAwait(false))
        {
            if (!dontRelease)
                context.Release(ReleaseAfter);
            return;
        }
        try
        {
            await proceed().ConfigureAwait(false);
        }
        finally
        {
            await atomics.UnlockAsync(lockKey, owner, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
