using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Queue.Contracts;

/// <summary>Contributes optional queue connections and storage backends to <see cref="QueueSetup"/>.</summary>
public interface IQueueBackend
{
    /// <summary>
    /// Finds the name and the reach of the connection that <see cref="CreateConnection"/> creates, or null when it creates none.
    /// The lock store is chosen from the answer, so the method must not connect.
    /// </summary>
    (string Name, StoreReach Reach)? FindConnection(IServiceProvider services);

    /// <summary>Creates a queue connection when its backing dependency is registered.</summary>
    /// <remarks>Defer network access until <see cref="IQueueDriver.ValidateDefault"/> or first use so tests can wrap the driver.</remarks>
    QueueConnection? CreateConnection(IServiceProvider services) => null;

    /// <summary>Creates a failed job store when its backing dependency is registered.</summary>
    IFailedJobStore? CreateFailedStore(IServiceProvider services) => null;

    /// <summary>Creates a batch store when its backing dependency is registered.</summary>
    IBatchStore? CreateBatchStore(IServiceProvider services) => null;
}
