using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Foundation;

/// <summary>One ordered provider set per host. All registration finishes before startup.</summary>
public sealed class ProviderRegistry
{
    private const string FailedProviderKey = "larasharp.provider.failed";

    private readonly List<IServiceProviderModule> providers = [];
    private readonly HashSet<Type> registered = [];
    private readonly List<Func<IServiceProvider, CancellationToken, Task>> booting = [];
    private readonly List<Func<IServiceProvider, CancellationToken, Task>> booted = [];
    private IServiceCollection? targetServices;
    private bool sealedRegistry;

    public IReadOnlyList<IServiceProviderModule> Providers => providers.AsReadOnly();
    public bool IsSealed => sealedRegistry;

    public void Register(IServiceCollection services, params IEnumerable<IServiceProviderModule> modules)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(modules);
        EnsureOpen(services);
        foreach (var module in modules)
        {
            ArgumentNullException.ThrowIfNull(module);
            if (!registered.Add(module.GetType()))
                throw new InvalidOperationException($"Duplicate provider: {module.GetType().FullName}");
            try
            {
                module.Register(services);
            }
            catch (Exception error)
            {
                error.Data[FailedProviderKey] ??= module.GetType().FullName;

                // The provider may already have changed the service collection.
                sealedRegistry = true;
                throw;
            }
            providers.Add(module);
        }
    }

    /// <summary>Names the provider whose <c>Register</c> threw this error, or null when the error has another cause.</summary>
    internal static string? FindFailedProvider(Exception error) => error.Data[FailedProviderKey] as string;

    public void Booting(Func<IServiceProvider, CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (sealedRegistry)
            throw new InvalidOperationException("Provider registration is closed.");
        booting.Add(callback);
    }

    public void Booted(Func<IServiceProvider, CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (sealedRegistry)
            throw new InvalidOperationException("Provider registration is closed.");
        booted.Add(callback);
    }

    public void Attach(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        EnsureOpen(services);
        sealedRegistry = true;
        FinishRegistration(services);
        var providerSnapshot = providers.ToArray();
        var bootingSnapshot = booting.ToArray();
        var bootedSnapshot = booted.ToArray();
        var descriptor = ServiceDescriptor.Singleton<IHostedService>(
            provider => new ProviderStartup(provider, providerSnapshot, bootingSnapshot, bootedSnapshot));
        var firstHostedService = -1;
        for (var i = 0; i < services.Count; i++)
        {
            if (services[i].ServiceType == typeof(IHostedService))
            {
                firstHostedService = i;
                break;
            }
        }

        if (firstHostedService >= 0)
            services.Insert(firstHostedService, descriptor);
        else
            services.Add(descriptor);
    }

    /// <summary>Runs and removes all pending <see cref="PostRegistration"/> callbacks in registration order.</summary>
    public static void FinishRegistration(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        List<PostRegistration> callbacks = [];
        for (var i = services.Count - 1; i >= 0; i--)
        {
            if (services[i].ServiceType == typeof(PostRegistration)
                && services[i].ImplementationInstance is PostRegistration callback)
            {
                callbacks.Add(callback);
                services.RemoveAt(i);
            }
        }
        callbacks.Reverse();
        foreach (var callback in callbacks)
            callback.Action(services);
    }

    private void EnsureOpen(IServiceCollection services)
    {
        if (sealedRegistry)
            throw new InvalidOperationException("Provider registration is closed.");
        if (targetServices is null)
            targetServices = services;
        else if (!ReferenceEquals(targetServices, services))
            throw new InvalidOperationException("Provider registry cannot be shared across different service collections.");
    }
}
