namespace Larasharp.Framework.Support;

/// <summary>Exposes the bound request or worker provider until its binding is revoked.</summary>
public abstract class ActiveScope
{
    private static readonly AsyncLocal<ActiveScope?> Binding = new();

    /// <summary>Gets the binding for the current asynchronous flow.</summary>
    public static ActiveScope? Current => Binding.Value;
    /// <summary>Gets the active services until the binding expires.</summary>
    public abstract IServiceProvider? Provider { get; }

    /// <summary>Runs work with a binding and revokes it on completion.</summary>
    public static async Task RunAsync(ActiveScope binding, Action revoke, Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(revoke);
        ArgumentNullException.ThrowIfNull(action);
        var previous = Binding.Value;
        Binding.Value = binding;
        try
        {
            await action().ConfigureAwait(false);
        }
        finally
        {
            revoke();
            Binding.Value = previous;
        }
    }

    /// <summary>Binds services for the duration of the work.</summary>
    public static Task RunAsync(IServiceProvider provider, Func<Task> action)
    {
        var binding = new ProviderScope(provider);
        return RunAsync(binding, () => binding.CurrentProvider = null, action);
    }

    private sealed class ProviderScope(IServiceProvider provider) : ActiveScope
    {
        /// <summary>Gets the active services until the binding expires.</summary>
        public override IServiceProvider? Provider => CurrentProvider;
        public IServiceProvider? CurrentProvider { get; set; } = provider;
    }
}
