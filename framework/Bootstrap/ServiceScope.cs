namespace Larasharp.Framework.Bootstrap;

public static class ServiceScope
{
    private static readonly AsyncLocal<Binding?> Active = new();

    public static ApplicationServices Services => Active.Value?.Services as ApplicationServices
        ?? throw new InvalidOperationException("No active application scope.");

    internal static NamedServices<TCache, TQueue, TStorage, TMail, TNotify, TEvent>
        Current<TCache, TQueue, TStorage, TMail, TNotify, TEvent>() =>
        Active.Value?.Services as NamedServices<TCache, TQueue, TStorage, TMail, TNotify, TEvent>
            ?? throw new InvalidOperationException("No matching active scope.");

    public static Task RunAsync(ApplicationServices services, Func<Task> action) => RunAsync((object)services, action);

    internal static async Task RunAsync(object services,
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
