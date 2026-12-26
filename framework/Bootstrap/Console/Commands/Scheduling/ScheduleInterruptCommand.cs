using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Scheduling;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Scheduling;

[CommandSignature("schedule:interrupt", "Ask running schedule workers and sub-minute runs to stop.")]
internal sealed class ScheduleInterruptCommand(string root) : ScopedCommand<Scheduler>(root)
{
    protected override Task ExecuteAsync(Scheduler service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(ScheduleCommands.InterruptAsync(service, output, token));
}
