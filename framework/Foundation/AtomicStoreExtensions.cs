using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Foundation;

/// <summary>Offers lock stores, and chooses the one that the whole application uses.</summary>
public static class AtomicStoreExtensions
{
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
        throw new InvalidOperationException(
            $"{feature}, but the lock store reaches only this {limit}. Install the queue package of your database, or set CACHE_STORE to a shared cache store.");
    }

    private static IAtomicStore Choose(IServiceProvider services)
    {
        var needed = services.GetServices<IAtomicStoreNeeds>()
            .SelectMany(needs => needs.Find(services))
            .Select(need => need.Reach)
            .DefaultIfEmpty(StoreReach.Process)
            .Max();
        var available = services.GetServices<AtomicStoreCandidate>()
            .Where(candidate => candidate.Reach(services) is not null)
            .OrderBy(candidate => candidate.Order)
            .ToArray();

        // A shared queue without a shared lock store still starts, so the store that reaches furthest is the best that is left.
        var chosen = available.FirstOrDefault(candidate => candidate.Reach(services) >= needed)
            ?? available.MaxBy(candidate => candidate.Reach(services))
            ?? throw new InvalidOperationException("No package offers a lock store for this application.");
        return chosen.Create(services);
    }
}
