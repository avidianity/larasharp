using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Databases;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("tenant:hostname {code} {--add=} {--remove=}", "Show, add, or remove the hostnames of a tenant.")]
internal sealed class TenantHostnameCommand(IDatabaseManager manager, TenantStore store, TenantHostnames hostnames) : TenantCommand(manager)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        var tenant = await FindAsync(store, context).ConfigureAwait(false);
        var token = context.CancellationToken;
        if (context.Option("add") is { } added)
            context.Output.Info($"Hostname '{await hostnames.AddAsync(tenant, added, token).ConfigureAwait(false)}' is added.");
        if (context.Option("remove") is { } removed)
            context.Output.Info($"Hostname '{await hostnames.RemoveAsync(tenant, removed, token).ConfigureAwait(false)}' is removed.");
        foreach (var hostname in await store.HostnamesAsync(tenant, token).ConfigureAwait(false))
            context.Output.Line(hostname);
        return CommandExitCodes.Success;
    }
}
