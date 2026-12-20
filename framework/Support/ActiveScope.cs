namespace Larasharp.Framework.Support;

/// <summary>Exposes the bound request or worker provider until its binding is revoked.</summary>
internal abstract class ActiveScope
{
    internal static AsyncLocal<ActiveScope?> Current { get; } = new();
    internal abstract IServiceProvider? Provider { get; }

    internal static async Task RunAsync(ActiveScope binding, Action revoke, Func<Task> action)
    {
        var previous = Current.Value;
        Current.Value = binding;
        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            revoke();
            Current.Value = previous;
        }
    }

    internal static Task RunAsync(IServiceProvider provider, Func<Task> action)
    {
        var binding = new ProviderScope(provider);
        return RunAsync(binding, () => binding.CurrentProvider = null, action);
    }

    private sealed class ProviderScope(IServiceProvider provider) : ActiveScope
    {
        internal override IServiceProvider? Provider => CurrentProvider;
        public IServiceProvider? CurrentProvider { get; set; } = provider;
    }
}
