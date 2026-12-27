using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Foundation;

/// <summary>A lock store that a package offers to the application.</summary>
/// <param name="Order">The place in the choice. The lowest order that reaches far enough wins.</param>
/// <param name="Reach">Who sees its locks, or null when this candidate takes no part in the choice, as when Redis is missing, or is configured but is not the default queue. It must not connect.</param>
/// <param name="Create">Creates the store. It must not connect either.</param>
public sealed record AtomicStoreCandidate(
    int Order, Func<IServiceProvider, StoreReach?> Reach, Func<IServiceProvider, IAtomicStore> Create);
