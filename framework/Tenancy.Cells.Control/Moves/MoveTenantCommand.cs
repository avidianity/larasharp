using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Commands;
using Larasharp.Framework.Tenancy.Operations;
using System.Globalization;

namespace Larasharp.Framework.Tenancy.Moves;

[CommandSignature(
    "tenant:move {tenant} {--to=} {--back} {--discard-changes} {--drain-limit=60} {--prepare-limit=}",
    "Move a tenant to another cell, or back to its old database. The limits are seconds for the work of the old cell and minutes for cell:prepare, which has 15 without the option.")]
internal sealed class MoveTenantCommand(ControlDatabase central, OperationConsole operations, MoveTenantAction action) : ControlCommand(central)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        var (tenant, cell, isBack) = (context.Argument("tenant")!, context.Option("to"), context.HasOption("back"));
        if (FindWrongOption(context, cell, isBack) is { } reason)
            return Refuse(context, reason);
        if (!TryRead(context.Option("drain-limit"), out var drainSeconds) || !TryRead(context.Option("prepare-limit") ?? "15", out var prepareMinutes))
            return Refuse(context, "The limits must be whole numbers from 1 to 1440.");
        var found = await MovingTenant.GetAsync(Central.Sql, tenant, context.CancellationToken).ConfigureAwait(false);
        var last = (await MoveRow.ListFinishedAsync(Central.Sql, tenant, context.CancellationToken).ConfigureAwait(false)).FirstOrDefault();
        var input = new MoveTenantInput(tenant, cell ?? "", isBack, last?.Id, drainSeconds, prepareMinutes);
        if (isBack)
            return await BackAsync(context, input, last).ConfigureAwait(false);
        var source = (await CellRow.ListAsync(Central.Sql, context.CancellationToken).ConfigureAwait(false)).Single(row => row.Id == found.Cell);
        return await operations.RunAsync(context, action, input with { SourceKeys = MoveCheck.DataKeysOf(source) }).ConfigureAwait(false);
    }

    private static string? FindWrongOption(ConsoleContext context, string? cell, bool isBack)
    {
        if (isBack ? cell is not null : cell is not { Length: > 0 } || context.HasOption("discard-changes"))
            return "Use either --to=<cell>, or --back with --discard-changes.";
        return isBack && context.Option("prepare-limit") is not null
            ? "--prepare-limit has no meaning with --back, because a way back runs no cell:prepare."
            : null;
    }

    private async Task<int> BackAsync(ConsoleContext context, MoveTenantInput input, MoveRow? last)
    {
        if (last is null or { IsBack: true })
        {
            context.Output.Error(last is null
                ? $"Tenant '{input.Tenant}' has no finished move, so there is no way back."
                : $"The last move of tenant '{input.Tenant}' was already a way back, at {MoveRow.Format(last.SwitchedAt)}.");
            return CommandExitCodes.Failure;
        }

        var old = (await CellRow.ListAsync(Central.Sql, context.CancellationToken).ConfigureAwait(false)).Single(row => row.Id == last.SourceCell).Name;
        return context.HasOption("discard-changes")
            ? await operations.RunAsync(context, action, input with { Cell = old }).ConfigureAwait(false)
            : Refuse(context, $"Tenant '{input.Tenant}' left cell '{old}' at {MoveRow.Format(last.SwitchedAt)}. The way back deletes every change of its data since then. Add --discard-changes when you want that.");
    }

    private static int Refuse(ConsoleContext context, string reason)
    {
        context.Output.Error(reason);
        return CommandExitCodes.Invalid;
    }

    private static bool TryRead(string? option, out int value) =>
        int.TryParse(option, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value is >= 1 and <= 1440;
}
