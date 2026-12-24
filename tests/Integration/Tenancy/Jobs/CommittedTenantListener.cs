using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Tests.Support.Queue;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

[AfterCommit]
internal sealed class CommittedTenantListener(IServiceProvider services, IDatabaseConnection database) : IListener<DirectTenantEvent>
{
    public async Task HandleAsync(DirectTenantEvent value, CancellationToken cancellationToken)
    {
        await database.ExecuteAsync($"insert into items (id, name) values ({Guid.NewGuid().ToString()}, {"committed " + value.Name})", cancellationToken).ConfigureAwait(false);
        services.GetRequiredService<Journal>().Add($"{TenantJobEvents.Tenant(services)}:committed {value.Name}");
    }
}
