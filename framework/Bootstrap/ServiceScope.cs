namespace Larasharp.Framework.Bootstrap;

public static class ServiceScope
{
    private static readonly AsyncLocal<Binding?> Active = new();

    public static ApplicationServices Services => Active.Value?.Services
        ?? throw new InvalidOperationException("No active application scope.");

    public static async Task RunAsync(ApplicationServices services, Func<Task> action)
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

    private sealed class Binding(ApplicationServices services)
    {
        public ApplicationServices? Services { get; set; } = services;
    }
}
