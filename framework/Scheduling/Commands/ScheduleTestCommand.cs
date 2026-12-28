using Larasharp.Framework.Console;

namespace Larasharp.Framework.Scheduling.Commands;

[CommandSignature("schedule:test {--name=}", "Run a scheduled job immediately without waiting for its schedule.")]
internal sealed class ScheduleTestCommand(Scheduler scheduler) : ConsoleCommand
{
    public override Task<int> ExecuteAsync(ConsoleContext context) =>
        ScheduleCommands.TestAsync(scheduler, context.Arguments.Get("name"), context.Output.Writer, context.Output.ErrorWriter, context.CancellationToken);
}
