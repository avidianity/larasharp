using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

[AfterCommit]
internal sealed class CommittedTenantListener(IServiceProvider services) : IListener<DirectTenantEvent>
{
    public Task HandleAsync(DirectTenantEvent value, CancellationToken cancellationToken) =>
        value.RecordAsync("committed", services, cancellationToken);
}
