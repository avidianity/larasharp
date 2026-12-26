using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Commands;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Deploys;

[CommandSignature(
    "cell:switch {name} {--version=} {--url=} {--description=}",
    "Send the requests of a cell to the processes of another version, and wait until the old ones may stop.")]
internal sealed class CellSwitchCommand(ControlDatabase central, OperationConsole operations, SwitchCellAction action) : ControlCommand(central)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        if (context.Option("version") is not { Length: > 0 } version
            || context.Option("url") is not { Length: > 0 } url
            || context.Option("description") is not { Length: > 0 } file)
        {
            throw new TenancyException(
                "Set --version to the new version, --url to the address of its web processes, and --description to the file with the output of its 'cell:describe'.");
        }

        var description = await ApplicationDescription.ReadFileAsync(file, context.CancellationToken).ConfigureAwait(false);
        var cell = await CellRow.GetAsync(Central.Sql, context.Argument("name")!, context.CancellationToken).ConfigureAwait(false);
        var input = SwitchCellInput.Create(cell, version, url, description);
        return input.IsDoneFor(cell)
            ? await FinishAsync(context, cell, input).ConfigureAwait(false)
            : await operations.RunAsync(context, action, input).ConfigureAwait(false);
    }

    /// <summary>
    /// Finishes the operation that changed the cell, because only that one knows the old version. Without one there is nothing to do,
    /// and the processes at this address can be the only ones, so the output says nothing about processes that may stop.
    /// </summary>
    private async Task<int> FinishAsync(ConsoleContext context, CellRow cell, SwitchCellInput input)
    {
        if (!input.HasDescriptionOf(cell))
        {
            throw new TenancyException(
                $"Cell '{input.Name}' already uses version {input.Version} at {input.Url}, but with another description, so nothing changed. To finish an earlier switch, repeat it with its own description. If the keys, jobs or migrations of this version changed, start its processes at another address and switch to that one. Do not stop any process because of this message.");
        }

        var table = new OperationTable(Central.Sql);
        var last = await table.FindLastSwitchAsync(input.Id, input.Version, input.Url, input.Description, context.CancellationToken).ConfigureAwait(false);
        if (last is null or { IsDone: true } or { IsUndone: true })
        {
            context.Output.Info($"Cell '{input.Name}' already uses version {input.Version} at {input.Url}, so nothing changed.");
            return CommandExitCodes.Success;
        }

        await table.RetryAsync(last.Id, mayTurnAround: false, CancellationToken.None).ConfigureAwait(false);
        return await operations.FollowAsync(context, last.Id).ConfigureAwait(false);
    }
}
