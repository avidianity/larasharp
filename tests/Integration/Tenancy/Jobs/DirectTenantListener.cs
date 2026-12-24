using Larasharp.Framework.Events.Contracts;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

internal sealed class DirectTenantListener(IServiceProvider services) : IListener<DirectTenantEvent>
{
    public Task HandleAsync(DirectTenantEvent value, CancellationToken cancellationToken) =>
        value.RecordAsync("direct", services, cancellationToken);
}
