using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Scheduling;

namespace Larasharp.App.Console.Commands.Scheduling;

internal sealed class ScheduleListCommand(string root) : ScopedCommand<Scheduler>(root, "schedule:list {--next} {--timezone=}")
{
    protected override Task ExecuteAsync(Scheduler service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckErrorAsync(error => ScheduleCommands.ListAsync(
            service, arguments.Has("next"), arguments.Get("timezone"), output, error, token));
}
