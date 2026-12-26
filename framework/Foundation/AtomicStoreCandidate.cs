using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Foundation;

/// <summary>A lock store that a package offers to the application.</summary>
/// <param name="Name">The name for messages, as <c>job_atomics</c>.</param>
/// <param name="Order">The place in the choice. The lowest order that reaches far enough wins.</param>
/// <param name="Reach">Who sees its locks, or null when the application does not configure what the store needs. It must not connect.</param>
/// <param name="Create">Creates the store. It must not connect either.</param>
public sealed record AtomicStoreCandidate(
    string Name, int Order, Func<IServiceProvider, StoreReach?> Reach, Func<IServiceProvider, IAtomicStore> Create);
