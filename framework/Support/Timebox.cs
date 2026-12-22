using System.Runtime.ExceptionServices;

namespace Larasharp.Framework.Support;

public sealed class Timebox
{
    private readonly TimeProvider time;
    private readonly AsyncLocal<CallState?> current = new();
    private readonly CallState? boundState;

    public Timebox(TimeProvider? time = null)
        : this(time, null)
    {
    }

    private Timebox(TimeProvider? time, CallState? boundState)
    {
        this.time = time ?? TimeProvider.System;
        this.boundState = boundState;
    }

    public bool ShouldReturnEarly => (boundState ?? current.Value)?.EarlyReturn ?? false;

    public Timebox ReturnEarly()
    {
        SetEarlyReturn(true);
        return this;
    }

    public Timebox DontReturnEarly()
    {
        SetEarlyReturn(false);
        return this;
    }

    public async Task<T> CallAsync<T>(
        Func<Timebox, CancellationToken, Task<T>> callback,
        TimeSpan minimumDuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ArgumentOutOfRangeException.ThrowIfLessThan(minimumDuration, TimeSpan.Zero);

        var state = new CallState();
        var previous = current.Value;
        current.Value = state;
        var callBox = new Timebox(time, state);
        var start = time.GetTimestamp();
        ExceptionDispatchInfo? callbackFailure = null;
        T result = default!;

        try
        {
            result = await callback(callBox, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            callbackFailure = ExceptionDispatchInfo.Capture(error);
        }
        finally
        {
            current.Value = previous;
        }

        await PadRemainingAsync(state, start, minimumDuration, callbackFailure is not null, cancellationToken).ConfigureAwait(false);
        callbackFailure?.Throw();
        return result;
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

    private void SetEarlyReturn(bool value)
    {
        var state = boundState ?? current.Value;
        if (state is null)
        {
            state = new CallState();
            current.Value = state;
        }

        state.EarlyReturn = value;
    }

    private async Task PadRemainingAsync(
        CallState state,
        long start,
        TimeSpan minimumDuration,
        bool hasCallbackFailure,
        CancellationToken cancellationToken)
    {
        if (state.EarlyReturn || cancellationToken.IsCancellationRequested)
            return;

        var remaining = minimumDuration - time.GetElapsedTime(start);
        if (remaining <= TimeSpan.Zero)
            return;

        try
        {
            await Task.Delay(remaining, time, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (hasCallbackFailure && error is not OutOfMemoryException)
        {
            // Never let delay cancellation or failure mask an exception thrown by the callback.
        }
    }

    private sealed class CallState
    {
        private volatile bool earlyReturn;

        public bool EarlyReturn
        {
            get => earlyReturn;
            set => earlyReturn = value;
        }
    }
}
