using Larasharp.Framework.Events.Contracts;

namespace Larasharp.Tests.Unit.Authentication;

internal sealed class RecordingEventDispatcher : IEventDispatcher
{
    public List<object> Dispatched { get; } = [];

    public Task DispatchAsync(object value, CancellationToken cancellationToken)
    {
        Dispatched.Add(value);
        return Task.CompletedTask;
    }

    public Task DeferAsync(Func<Task> work, CancellationToken cancellationToken, params Type[] events) => work();

    public Task<TResult> DeferAsync<TResult>(Func<Task<TResult>> work, CancellationToken cancellationToken, params Type[] events) => work();
}
