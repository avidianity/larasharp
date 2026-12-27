using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Foundation;

/// <summary>Offers lock stores, and chooses the one that the whole application uses.</summary>
public static class AtomicStoreExtensions
{
    private static readonly AtomicStoreCandidate Memory = new(
        6, _ => StoreReach.Process, provider => new MemoryAtomicStore(provider.GetService<TimeProvider>() ?? TimeProvider.System));

    /// <summary>Offers the same process store whether the application installs the queue, the cache or both.</summary>
    public static void AddMemoryAtomicStore(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!services.Any(descriptor => ReferenceEquals(descriptor.ImplementationInstance, Memory)))
            services.AddAtomicStore(Memory);
    }

    /// <summary>Offers a lock store. An <see cref="IAtomicStore"/> that the application registers itself always wins.</summary>
    /// <param name="services">The services of the application.</param>
    /// <param name="candidate">The store.</param>
    /// <returns>The same services.</returns>
    public static IServiceCollection AddAtomicStore(this IServiceCollection services, AtomicStoreCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(candidate);
        services.AddSingleton(candidate);
        services.TryAddSingleton(Choose);
        return services;
    }

    /// <summary>Refuses a feature whose locks would protect nothing, because too few processes see them.</summary>
    /// <param name="store">The lock store of the application.</param>
    /// <param name="feature">What needs the locks, as <c>The task 'reports' uses OnOneServer</c>.</param>
    /// <param name="reach">Who must see the locks.</param>
    /// <exception cref="InvalidOperationException">The store does not reach far enough.</exception>
    public static void RequireReach(this IAtomicStore store, string feature, StoreReach reach)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(feature);
        if (store.Reach >= reach)
            return;
        var limit = store.Reach == StoreReach.Process ? "process" : "machine";
        throw Refusal($"{feature}, but the lock store reaches only this {limit}.");
    }

    private static InvalidOperationException Refusal(string reason)
    {
        var error = new InvalidOperationException($"{reason} Set CACHE_STORE to a shared cache and configure its server.");
        error.Data["larasharp.config.safe"] = true;
        return error;
    }

    private static IAtomicStore Choose(IServiceProvider services)
    {
        var need = services.GetServices<IAtomicStoreNeeds>()
            .SelectMany(needs => needs.Find(services))
            .MaxBy(item => item.Reach);
        var needed = need?.Reach ?? StoreReach.Process;
        var chosen = services.GetServices<AtomicStoreCandidate>()
            .OrderBy(candidate => candidate.Order)
            .FirstOrDefault(candidate => candidate.Reach(services) >= needed);
        if (chosen is null)
        {
            if (need is null)
                throw new InvalidOperationException("No package offers a lock store for this application.");
            var scope = needed == StoreReach.Everywhere ? "servers" : "processes";
            throw Refusal($"{need.Reason} is shared across {scope}, but no lock store reaches them all.");
        }
        return chosen.Create(services);
    }
}
