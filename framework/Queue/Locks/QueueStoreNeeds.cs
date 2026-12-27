using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Queue.Locks;

/// <summary>Asks for locks that reach as far as each queue connection, because its workers can run anywhere it reaches.</summary>
internal sealed class QueueStoreNeeds : IAtomicStoreNeeds
{
    public IEnumerable<AtomicStoreNeed> Find(IServiceProvider services)
    {
        foreach (var connection in services.GetServices<QueueConnection>())
            yield return Need(connection.Name, connection.Driver.Reach);

        // Creating the connection of a backend can already connect, so the backend answers without it.
        foreach (var backend in services.GetServices<IQueueBackend>())
        {
            if (backend.FindConnection(services) is var (name, reach))
                yield return Need(name, reach);
        }
    }

    private static AtomicStoreNeed Need(string connection, StoreReach reach) => new(Describe(connection), reach);

    internal static string Describe(string connection) =>
        DriverName.IsValid(connection) ? $"The queue connection '{connection}'" : "The queue connection";
}
