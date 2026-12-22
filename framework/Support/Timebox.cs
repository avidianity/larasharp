namespace Larasharp.Framework.Support;

public sealed class Timebox(TimeProvider? time = null)
{
    private readonly TimeProvider time = time ?? TimeProvider.System;
    private bool earlyReturn;

    public bool ShouldReturnEarly => earlyReturn;

    public Timebox ReturnEarly()
    {
        earlyReturn = true;
        return this;
    }

    public Timebox DontReturnEarly()
    {
        earlyReturn = false;
        return this;
    }

    public async Task<T> CallAsync<T>(
        Func<Timebox, CancellationToken, Task<T>> callback,
        TimeSpan minimumDuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumDuration, TimeSpan.Zero);

        earlyReturn = false;
        var start = time.GetTimestamp();
        try
        {
            return await callback(this, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (!earlyReturn && !cancellationToken.IsCancellationRequested)
            {
                var remaining = minimumDuration - time.GetElapsedTime(start);
                if (remaining > TimeSpan.Zero)
                    await Task.Delay(remaining, time, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public Task CallAsync(
        Func<Timebox, CancellationToken, Task> callback,
        TimeSpan minimumDuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return CallAsync<bool>(async (box, ct) =>
        {
            await callback(box, ct).ConfigureAwait(false);
            return true;
        }, minimumDuration, cancellationToken);
    }
}
