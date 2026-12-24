using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Tests.Support.Queue;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>An event whose listeners run in the process that dispatches it.</summary>
internal sealed record DirectTenantEvent(string Name)
{
    /// <summary>Writes a step to the tenant database of the listener, and to the journal.</summary>
    internal async Task RecordAsync(string step, IServiceProvider services, IDatabaseConnection database, CancellationToken cancellationToken)
    {
        await database.ExecuteAsync($"insert into items (id, name) values ({Guid.NewGuid().ToString()}, {step + " " + Name})", cancellationToken).ConfigureAwait(false);
        services.GetRequiredService<Journal>().Add($"{TenantJobEvents.Tenant(services)}:{step} {Name}");
    }
}
