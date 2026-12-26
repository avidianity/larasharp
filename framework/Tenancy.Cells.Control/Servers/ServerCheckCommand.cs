using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Commands;

namespace Larasharp.Framework.Tenancy.Servers;

[CommandSignature("server:check", "Compare the central database with the tenant databases of all servers. It changes nothing.")]
internal sealed class ServerCheckCommand(ControlDatabase central, ServerCheck check) : ControlCommand(central)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        var revision = await ReadRevisionAsync(context.CancellationToken).ConfigureAwait(false);
        var problems = await check.FindProblemsAsync(context.CancellationToken).ConfigureAwait(false);
        foreach (var problem in problems)
            context.Output.Line(CellText.Clean(problem, limit: int.MaxValue));
        if (problems.Count == 0)
        {
            context.Output.Info("The check found no problem.");
            return CommandExitCodes.Success;
        }

        context.Output.Error($"The check found {problems.Count} problems.");
        if (await ReadRevisionAsync(context.CancellationToken).ConfigureAwait(false) != revision)
            context.Output.Warn("Another command changed a tenant or a cell during the check, so run the check again.");
        return CommandExitCodes.Failure;
    }

    private async Task<Guid> ReadRevisionAsync(CancellationToken cancellationToken) =>
        (await Central.Sql.ListAsync("read_revision", static reader => reader.Get<Guid>(0), cancellationToken).ConfigureAwait(false)).FirstOrDefault();
}
