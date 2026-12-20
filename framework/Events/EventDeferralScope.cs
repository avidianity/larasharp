namespace Larasharp.Framework.Events;

internal sealed class EventDeferralScope
{
    private readonly AsyncLocal<Deferral?> current = new();

    public bool TryCapture(object value)
    {
        var concrete = value.GetType();
        if (concrete.IsDefined(typeof(InlineEventAttribute), true))
            return false;
        if (current.Value?.Match(concrete) is not { } scope)
            return false;
        scope.Add(value);
        return true;
    }

    public Task DeferAsync(Func<Task> work, Func<object, CancellationToken, Task> dispatch, Type[] events, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return DeferAsync(async () =>
        {
            await work().ConfigureAwait(false);
            return true;
        }, dispatch, events, cancellationToken);
    }

    public async Task<TResult> DeferAsync<TResult>(
        Func<Task<TResult>> work,
        Func<object, CancellationToken, Task> dispatch,
        Type[] events,
        CancellationToken cancellationToken)
    {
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
            current.Value = previous;
            foreach (var pending in scope.Snapshot())
            {
                cancellationToken.ThrowIfCancellationRequested();
                await dispatch(pending, cancellationToken).ConfigureAwait(false);
            }
            return result;
        }
        finally
        {
            current.Value = previous;
        }
    }

    private sealed class Deferral(Type[] filter, Deferral? parent)
    {
        private readonly Lock gate = new();
        private readonly List<object> events = [];

        public Deferral? Match(Type concrete) =>
            Captures(concrete) ? this : parent?.Match(concrete);

        private bool Captures(Type concrete) =>
            filter.Length == 0 || filter.Any(type => type.IsAssignableFrom(concrete));

        public void Add(object value)
        {
            lock (gate)
                events.Add(value);
        }

        public object[] Snapshot()
        {
            lock (gate)
                return [.. events];
        }
    }
}
