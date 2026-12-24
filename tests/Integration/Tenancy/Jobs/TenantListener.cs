using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Tests.Support.Queue;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

[ShouldQueue]
internal sealed class TenantListener(IServiceProvider services, IDatabaseConnection database) : IListener<TenantEvent>
{
    public async Task HandleAsync(TenantEvent value, CancellationToken cancellationToken)
    {
        await database.ExecuteAsync($"insert into items (id, name) values ('listener', {value.Name})", cancellationToken).ConfigureAwait(false);
        services.GetRequiredService<Journal>().Add($"{TenantJobEvents.Tenant(services)}:listener {value.Name}");
    }
}
