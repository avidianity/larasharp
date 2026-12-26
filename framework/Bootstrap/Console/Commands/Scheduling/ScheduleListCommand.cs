using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Scheduling;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Scheduling;

[CommandSignature("schedule:list {--next} {--timezone=}", "List scheduled jobs and their next run.")]
internal sealed class ScheduleListCommand(string root) : ScopedCommand<Scheduler>(root)
{
    protected override Task ExecuteAsync(Scheduler service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckErrorAsync(error => ScheduleCommands.ListAsync(
            service, arguments.Has("next"), arguments.Get("timezone"), output, error, token));
}
