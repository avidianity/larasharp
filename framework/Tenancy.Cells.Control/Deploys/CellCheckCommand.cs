using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Commands;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Processes;

namespace Larasharp.Framework.Tenancy.Deploys;

[CommandSignature("cell:check {name} {--description=}", "Check whether a cell may get a new version. It changes nothing.")]
internal sealed class CellCheckCommand(ControlDatabase central, CellCheck check) : ControlCommand(central)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        if (context.Option("description") is not { Length: > 0 } file)
            throw new TenancyException("Set --description to the file with the output of 'cell:describe' of the new version.");
        var name = context.Argument("name")!;
        var description = await ApplicationDescription.ReadFileAsync(file, context.CancellationToken).ConfigureAwait(false);
        var revision = await CellRouting.ReadAsync(Central.Sql, context.CancellationToken).ConfigureAwait(false);
        var (problems, warnings) = await check.FindProblemsAsync(name, description, context.CancellationToken).ConfigureAwait(false);
        var hasChanged = await CellRouting.ReadAsync(Central.Sql, context.CancellationToken).ConfigureAwait(false) != revision;
        foreach (var problem in problems)
            context.Output.Line(CellText.Clean(problem, limit: int.MaxValue));
        foreach (var warning in warnings)
            context.Output.Warn(CellText.Clean(warning, limit: int.MaxValue));
        if (hasChanged)
            context.Output.Error("Another command changed a tenant or a cell during the check, so run the check again.");
        if (problems.Count > 0)
            context.Output.Error($"Version {CellText.Clean(description.Version)} must not go to cell '{name}'. The check found {(problems.Count == 1 ? "1 problem" : $"{problems.Count} problems")}.");
        if (hasChanged || problems.Count > 0)
            return CommandExitCodes.Failure;
        context.Output.Info($"Version {CellText.Clean(description.Version)} may go to cell '{name}'. The check found no problem{(warnings.Count > 0 ? ", but read the warnings" : "")}.");
        return CommandExitCodes.Success;
    }
}
