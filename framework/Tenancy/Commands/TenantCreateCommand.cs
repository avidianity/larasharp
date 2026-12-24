using Larasharp.Framework.Console;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Databases;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature(
    "tenant:create {code} {--name=} {--hostname=*} {--time-zone=} {--seed}",
    "Create a tenant with its own database. Run it again to continue a stopped run.")]
internal sealed class TenantCreateCommand(IDatabaseManager manager, TenantCreator creator) : TenantCommand(manager)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        var draft = new NewTenant(
            context.Argument("code")!,
            context.Option("name"),
            context.Option("time-zone"),
            context.OptionsOf("hostname"),
            context.HasOption("seed"));
        var tenant = await creator.CreateAsync(draft, context.Output.Line, context.CancellationToken).ConfigureAwait(false);
        context.Output.Info($"Tenant '{tenant.Code}' is active.");
        return CommandExitCodes.Success;
    }
}
