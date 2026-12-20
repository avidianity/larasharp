using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Scheduling;

namespace Larasharp.App.Console.Commands.Scheduling;

internal sealed class ScheduleListCommand(string root) : ScopedCommand<Scheduler>(root, "schedule:list")
{
    protected override Task ExecuteAsync(Scheduler service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(JobCommands.ScheduleListAsync(service, output, token));
}
