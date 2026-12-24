using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

[AfterCommit]
internal sealed class CommittedTenantListener(IServiceProvider services, IDatabaseConnection database) : IListener<DirectTenantEvent>
{
    public Task HandleAsync(DirectTenantEvent value, CancellationToken cancellationToken) =>
        value.RecordAsync("committed", services, database, cancellationToken);
}
