using Larasharp.Framework.Console;
using Larasharp.Framework.Scheduling;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Scheduling;

internal sealed class ScheduleWorkCommand(string root) : ScopedCommand<Scheduler>(root, "schedule:work")
{
    protected override Task ExecuteAsync(Scheduler service, Arguments arguments, TextWriter output, CancellationToken token) =>
        service.WorkAsync(token);
}
