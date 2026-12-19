namespace Larasharp.Framework.Bootstrap;

public static class ServiceScope
{
    private static readonly AsyncLocal<Binding?> Active = new();

    public static NamedServices<TCache, TQueue, TStorage, TMail, TNotify, TEvent>
        Current<TCache, TQueue, TStorage, TMail, TNotify, TEvent>() =>
        Active.Value?.Services as NamedServices<TCache, TQueue, TStorage, TMail, TNotify, TEvent>
            ?? throw new InvalidOperationException("No matching active scope.");

    public static async Task RunAsync<TCache, TQueue, TStorage, TMail, TNotify, TEvent>(
        NamedServices<TCache, TQueue, TStorage, TMail, TNotify, TEvent> services,
        Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(action);
        var previous = Active.Value;
        var binding = new Binding(services);
        Active.Value = binding;
        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            binding.Services = null;
            Active.Value = previous;
        }
    }

    private sealed class Binding(object services)
    {
        public object? Services { get; set; } = services;
    }
}
