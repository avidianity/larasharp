using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Scheduling;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Scheduling;

internal sealed class ScheduleTestCommand(string root) : ScopedCommand<Scheduler>(root, "schedule:test {--name=}")
{
    protected override Task ExecuteAsync(Scheduler service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckErrorAsync(error => ScheduleCommands.TestAsync(service, arguments.Get("name"), output, error, token));
}
