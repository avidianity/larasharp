namespace Larasharp.Framework.Http.Contracts;

/// <summary>Tracks per-caller request counts within fixed rate-limit windows.</summary>
public interface IThrottleStore
{
    ValueTask<(long Count, DateTimeOffset ResetAt)> IncrementAsync(
        string limiter,
        string caller,
        TimeSpan window,
        CancellationToken cancellationToken = default);

    /// <summary>Takes back one counted request. Does nothing when the window has ended.</summary>
    ValueTask DecrementAsync(string limiter, string caller, CancellationToken cancellationToken = default);
}
