using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Queue;

/// <summary>Registers the PostgreSQL queue connection, atomic store, failed store, and batch store.</summary>
public sealed class PostgresQueueServiceProvider : IServiceProviderModule
{
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IQueueBackend, PostgresQueueBackend>());
    }
}
