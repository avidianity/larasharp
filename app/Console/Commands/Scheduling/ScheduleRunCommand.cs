using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Scheduling;

namespace Larasharp.App.Console.Commands.Scheduling;

internal sealed class ScheduleRunCommand(string root) : ScopedCommand<Scheduler>(root, "schedule:run")
{
    protected override Task ExecuteAsync(Scheduler service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(JobCommands.ScheduleRunAsync(service, output, token));
}
