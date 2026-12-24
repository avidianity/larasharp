using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Events.Contracts;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

internal sealed class DirectTenantListener(IServiceProvider services, IDatabaseConnection database) : IListener<DirectTenantEvent>
{
    public Task HandleAsync(DirectTenantEvent value, CancellationToken cancellationToken) =>
        value.RecordAsync("direct", services, database, cancellationToken);
}
