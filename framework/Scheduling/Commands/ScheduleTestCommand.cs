using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Scheduling.Commands;

[CommandSignature("schedule:test {--name=}", "Run a scheduled job immediately without waiting for its schedule.")]
internal sealed class ScheduleTestCommand(Scheduler scheduler) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        CommandCheck.SucceedsAsync(error => ScheduleCommands.TestAsync(scheduler, arguments.Get("name"), output, error, cancellationToken));
}
