using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Scheduling;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Scheduling;

internal sealed class ScheduleClearCacheCommand(string root) : ScopedCommand<Scheduler>(root, "schedule:clear-cache")
{
    protected override Task ExecuteAsync(Scheduler service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(JobCommands.ScheduleClearCacheAsync(service, output, token));
}
