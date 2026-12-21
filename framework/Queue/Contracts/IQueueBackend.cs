namespace Larasharp.Framework.Queue.Contracts;

/// <summary>Contributes optional queue connections and storage backends to <see cref="QueueSetup"/>.</summary>
public interface IQueueBackend
{
    /// <summary>Gets the queue connection name for which this backend's atomic store takes precedence, if any.</summary>
    string? PreferredAtomicConnection => null;

    /// <summary>Creates a queue connection when its backing dependency is registered.</summary>
    QueueConnection? CreateConnection(IServiceProvider services) => null;

    /// <summary>Creates an atomic store when its backing dependency is registered.</summary>
    IAtomicStore? CreateAtomics(IServiceProvider services) => null;

    /// <summary>Creates a failed job store when its backing dependency is registered.</summary>
    IFailedJobStore? CreateFailedStore(IServiceProvider services) => null;

    /// <summary>Creates a batch store when its backing dependency is registered.</summary>
    IBatchStore? CreateBatchStore(IServiceProvider services) => null;
}
