using Larasharp.Framework.Support;

namespace Larasharp.Framework.Bootstrap;

public static class ServiceScope
{
    public static ApplicationServices Services => (ActiveScope.Current.Value as Binding)?.Services
        ?? throw new InvalidOperationException("No active application scope.");

    public static async Task RunAsync(ApplicationServices services, Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(action);
        var previous = ActiveScope.Current.Value;
        var binding = new Binding(services);
        ActiveScope.Current.Value = binding;
        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            binding.Services = null;
            ActiveScope.Current.Value = previous;
        }
    }

    private sealed class Binding(ApplicationServices services) : ActiveScope
    {
        internal override IServiceProvider? Provider => Services?.Provider;
        public ApplicationServices? Services { get; set; } = services;
    }
}
