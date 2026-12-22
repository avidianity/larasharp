using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Scheduling;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Scheduling;

internal sealed class ScheduleInterruptCommand(string root) : ScopedCommand<Scheduler>(root, "schedule:interrupt")
{
    protected override Task ExecuteAsync(Scheduler service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(ScheduleCommands.InterruptAsync(service, output, token));
}
