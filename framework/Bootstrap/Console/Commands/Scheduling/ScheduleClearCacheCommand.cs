using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Scheduling;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Scheduling;

[CommandSignature("schedule:clear-cache", "Clear stored overlap locks for scheduled jobs.")]
internal sealed class ScheduleClearCacheCommand(string root) : ScopedCommand<Scheduler>(root)
{
    protected override Task ExecuteAsync(Scheduler service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(JobCommands.ScheduleClearCacheAsync(service, output, token));
}
