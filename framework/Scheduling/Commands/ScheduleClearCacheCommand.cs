using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Scheduling.Commands;

[CommandSignature("schedule:clear-cache", "Clear stored overlap locks for scheduled jobs.")]
internal sealed class ScheduleClearCacheCommand(Scheduler scheduler) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        CommandCheck.SucceedsAsync(ScheduleCommands.ClearCacheAsync(scheduler, output, cancellationToken));
}
