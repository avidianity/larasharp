using Larasharp.Framework.Console;

namespace Larasharp.Framework.Scheduling.Commands;

[CommandSignature("schedule:work", "Run the scheduler until stopped.")]
internal sealed class ScheduleWorkCommand(Scheduler scheduler) : ConsoleCommand
{
    public override async Task<int> ExecuteAsync(ConsoleContext context)
    {
        using var output = new ScheduleOutput(TextWriter.Synchronized(context.Output.ErrorWriter));
        await scheduler.WorkAsync(context.CancellationToken).ConfigureAwait(false);
        return CommandExitCodes.Success;
    }
}
