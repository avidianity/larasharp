using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Commands;

/// <summary>Moves a tenant from one of the allowed states to another state.</summary>
internal abstract class TenantStatusCommand(IDatabaseManager manager, TenantStore store, TenantStatus target, TenantStatus[] allowed)
    : TenantCommand(manager)
{
    protected sealed override async Task<int> RunAsync(ConsoleContext context)
    {
        var tenant = await FindAsync(store, context).ConfigureAwait(false);
        var status = Tenant.StatusToString(tenant.Status);
        if (tenant.Status == target)
        {
            context.Output.Info($"Tenant '{tenant.Code}' is already {status}.");
            return CommandExitCodes.Success;
        }

        if (!allowed.Contains(tenant.Status))
            throw new TenancyException($"Tenant '{tenant.Code}' is {status}, so it cannot become {Tenant.StatusToString(target)}.");
        if (!await store.ChangeStatusAsync(tenant, target, context.CancellationToken).ConfigureAwait(false))
            throw new TenancyException($"Another command changed tenant '{tenant.Code}' at the same time. Run 'tenant:list' to see its status.");
        context.Output.Info($"Tenant '{tenant.Code}' is {Tenant.StatusToString(target)}. Every server knows it within TENANCY_CACHE_SECONDS.");
        return CommandExitCodes.Success;
    }
}
