using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Tests.Support.Queue;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

internal sealed class DirectTenantListener(IServiceProvider services, IDatabaseConnection database) : IListener<DirectTenantEvent>
{
    public async Task HandleAsync(DirectTenantEvent value, CancellationToken cancellationToken)
    {
        await database.ExecuteAsync($"insert into items (id, name) values ({Guid.NewGuid().ToString()}, {"direct " + value.Name})", cancellationToken).ConfigureAwait(false);
        services.GetRequiredService<Journal>().Add($"{TenantJobEvents.Tenant(services)}:direct {value.Name}");
    }
}
