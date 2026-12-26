using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Scheduling.Commands;

[CommandSignature("schedule:work", "Run the scheduler until stopped.")]
internal sealed class ScheduleWorkCommand(Scheduler scheduler) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        scheduler.WorkAsync(cancellationToken);
}
