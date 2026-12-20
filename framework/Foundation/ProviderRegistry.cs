using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Foundation;

/// <summary>One ordered provider set per host. All registration finishes before startup.</summary>
public sealed class ProviderRegistry
{
    private readonly List<IServiceProviderModule> providers = [];
    private readonly HashSet<Type> registered = [];
    private bool sealedRegistry;

    public void Register(IServiceCollection services, params IEnumerable<IServiceProviderModule> modules)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(modules);
        if (sealedRegistry)
            throw new InvalidOperationException("Provider registration is closed.");
        foreach (var module in modules)
        {
            if (!registered.Add(module.GetType()))
                throw new InvalidOperationException($"Duplicate provider: {module.GetType().FullName}");
            try
            {
                module.Register(services);
            }
            catch
            {
                // The provider may already have changed the service collection.
                sealedRegistry = true;
                throw;
            }
            providers.Add(module);
        }
    }

    public void Attach(IServiceCollection services)
    {
        if (sealedRegistry)
            throw new InvalidOperationException("Provider registration is closed.");
        sealedRegistry = true;
        services.AddHostedService(provider => new ProviderStartup(provider, providers));
    }
}
