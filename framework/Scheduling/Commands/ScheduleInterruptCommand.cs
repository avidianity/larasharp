using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Scheduling.Commands;

[CommandSignature("schedule:interrupt", "Ask running schedule workers and sub-minute runs to stop.")]
internal sealed class ScheduleInterruptCommand(Scheduler scheduler) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        CommandCheck.SucceedsAsync(ScheduleCommands.InterruptAsync(scheduler, output, cancellationToken));
}
