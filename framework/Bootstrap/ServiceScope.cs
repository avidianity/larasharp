using Larasharp.Framework.Support;

namespace Larasharp.Framework.Bootstrap;

public static class ServiceScope
{
    public static ApplicationServices Services => (ActiveScope.Current.Value as Binding)?.Services
        ?? throw new InvalidOperationException("No active application scope.");

    public static Task RunAsync(ApplicationServices services, Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(action);
        var binding = new Binding(services);
        return ActiveScope.RunAsync(binding, () => binding.Services = null, action);
    }

    private sealed class Binding(ApplicationServices services) : ActiveScope
    {
        internal override IServiceProvider? Provider => Services?.Provider;
        public ApplicationServices? Services { get; set; } = services;
    }
}
