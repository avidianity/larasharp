using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("tenant:run {code} {command*}", "Run another command inside a tenant. Put '--' before a command with options.")]
internal sealed class TenantRunCommand(IDatabaseManager manager, TenantStore store, TenancyManager tenancy, ICommandLine commandLine)
    : TenantCommand(manager)
{
    private static readonly string[] CentralNamespaces = ["migrate:", "db:", "tenant:", "queue:", "schedule:"];
    private static readonly string[] CentralCommands = ["migrate", "down", "up", "serve"];

    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        var tenant = await FindAsync(store, context).ConfigureAwait(false);
        if (tenant.Status is TenantStatus.Closed or TenantStatus.Provisioning)
            throw new TenancyException($"Tenant '{tenant.Code}' is {Tenant.StatusToString(tenant.Status)}.");
        var arguments = context.ArgumentsOf("command");
        if (CentralCommands.Contains(arguments[0]) || CentralNamespaces.Any(prefix => arguments[0].StartsWith(prefix, StringComparison.Ordinal)))
            throw new TenancyException($"'{arguments[0]}' works on the central application, not on a tenant. Tenant databases have the 'tenant:migrate' and 'tenant:db:seed' commands.");
        return await tenancy.RunAmbientAsync(tenant, () => commandLine.RunAsync(
            arguments, context.Output.Writer, context.Output.ErrorWriter, context.CancellationToken)).ConfigureAwait(false);
    }
}
