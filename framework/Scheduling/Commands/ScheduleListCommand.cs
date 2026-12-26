using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Scheduling.Commands;

[CommandSignature("schedule:list {--next} {--timezone=}", "List scheduled jobs and their next run.")]
internal sealed class ScheduleListCommand(Scheduler scheduler) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        CommandCheck.SucceedsAsync(error => ScheduleCommands.ListAsync(
            scheduler, arguments.Has("next"), arguments.Get("timezone"), output, error, cancellationToken));
}
