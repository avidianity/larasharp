namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>A package that needs locks says here how far they must reach.</summary>
/// <remarks>The lock store is chosen from the answers, so an implementation must neither connect nor use <see cref="IAtomicStore"/>.</remarks>
public interface IAtomicStoreNeeds
{
    /// <summary>Gets one need for each thing that is shared.</summary>
    /// <param name="services">The services of the application.</param>
    /// <returns>The needs.</returns>
    IEnumerable<AtomicStoreNeed> Find(IServiceProvider services);
}
