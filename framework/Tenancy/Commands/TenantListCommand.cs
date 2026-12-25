using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Databases;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("tenant:list", "List the tenants with their status and hostnames.")]
internal sealed class TenantListCommand(IDatabaseManager manager, TenantStore store, TenantVisits visits) : TenantCommand(manager)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        var all = await store.ListAsync(context.CancellationToken).ConfigureAwait(false);
        var tenants = all.Where(tenant => visits.Check(tenant) != TenantAccess.Elsewhere).ToArray();
        if (tenants.Length == 0)
        {
            context.Output.Line("There are no tenants.");
            return CommandExitCodes.Success;
        }

        var hostnames = await store.AllHostnamesAsync(context.CancellationToken).ConfigureAwait(false);
        context.Output.Table(
            ["Code", "Name", "Status", "Time zone", "Hostnames"],
            tenants.Select(tenant => new[]
            {
                tenant.Code, tenant.Name, Tenant.StatusToString(tenant.Status), tenant.TimeZone, string.Join(", ", hostnames[tenant.Id]),
            }));
        return CommandExitCodes.Success;
    }
}
