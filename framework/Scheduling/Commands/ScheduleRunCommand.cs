using Larasharp.Framework.Console;

namespace Larasharp.Framework.Scheduling.Commands;

[CommandSignature("schedule:run", "Dispatch jobs due this minute.")]
internal sealed class ScheduleRunCommand(Scheduler scheduler) : ConsoleCommand
{
    public override Task<int> ExecuteAsync(ConsoleContext context) =>
        ScheduleCommands.RunAsync(scheduler, context.Output.Writer, context.Output.ErrorWriter, context.CancellationToken);
}
