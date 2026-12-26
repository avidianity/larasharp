using Larasharp.Framework.Console;
using Larasharp.Framework.Scheduling;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Scheduling;

[CommandSignature("schedule:work", "Run the scheduler until stopped.")]
internal sealed class ScheduleWorkCommand(string root) : ScopedCommand<Scheduler>(root)
{
    protected override Task ExecuteAsync(Scheduler service, Arguments arguments, TextWriter output, CancellationToken token) =>
        service.WorkAsync(token);
}
