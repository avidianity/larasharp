namespace Larasharp.Framework.Events;

/// <summary>Buffers selected events while an operation runs.</summary>
public sealed class EventDeferralScope
{
    private readonly AsyncLocal<Deferral?> current = new();

    /// <summary>Buffers an event when the active scope accepts it.</summary>
    public bool TryCapture(object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var concrete = value.GetType();
        if (concrete.IsDefined(typeof(InlineEventAttribute), true))
            return false;
        return current.Value?.TryCapture(concrete, value) ?? false;
    }

    /// <summary>Dispatches captured events after successful completion.</summary>
    public Task DeferAsync(Func<Task> work, Func<object, CancellationToken, Task> dispatch, Type[] events, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return DeferAsync(async () =>
        {
            await work().ConfigureAwait(false);
            return true;
        }, dispatch, events, cancellationToken);
    }

    /// <summary>Dispatches captured events after successful completion.</summary>
    public async Task<TResult> DeferAsync<TResult>(
        Func<Task<TResult>> work,
        Func<object, CancellationToken, Task> dispatch,
        Type[] events,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(events);
        if (events.Any(type => type is null))
            throw new ArgumentException("Event types must not contain null elements.", nameof(events));
        var previous = current.Value;
        var scope = new Deferral(events, previous);
        current.Value = scope;
        try
        {
            var result = await work().ConfigureAwait(false);
            var pendingEvents = scope.CompleteAndSnapshot();
            current.Value = previous;
            foreach (var pending in pendingEvents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await dispatch(pending, cancellationToken).ConfigureAwait(false);
            }
            return result;
        }
        finally
        {
            scope.Complete();
            current.Value = previous;
        }
    }

    private sealed class Deferral(Type[] filter, Deferral? parent)
    {
        private readonly Lock gate = new();
        private readonly List<object> events = [];
        private bool completed;

        /// <summary>Buffers an event when the active scope accepts it.</summary>
        public bool TryCapture(Type concrete, object value)
        {
            if (Captures(concrete) && TryAdd(value))
                return true;
            return parent?.TryCapture(concrete, value) ?? false;
        }

        private bool Captures(Type concrete) =>
            filter.Length == 0 || filter.Any(type => type.IsAssignableFrom(concrete));

        private bool TryAdd(object value)
        {
            lock (gate)
            {
                if (completed)
                    return false;
                events.Add(value);
                return true;
            }
        }

        public object[] CompleteAndSnapshot()
        {
            lock (gate)
            {
                completed = true;
                return [.. events];
            }
        }

        public void Complete()
        {
            lock (gate)
                completed = true;
        }
    }
}
