using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Queue;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>An event whose listeners run in the process that dispatches it.</summary>
internal sealed record DirectTenantEvent(string Name)
{
    /// <summary>Writes a step to the database of the listener's tenant, and to the journal.</summary>
    internal async Task RecordAsync(string step, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (services.GetRequiredService<ITenancy>().Current is not null)
            await services.GetRequiredService<IDatabaseConnection>()
                .ExecuteAsync($"insert into items (id, name) values ({Guid.NewGuid().ToString()}, {step + " " + Name})", cancellationToken).ConfigureAwait(false);
        services.GetRequiredService<Journal>().Add($"{TenantJobEvents.Tenant(services)}:{step} {Name}");
    }
}
