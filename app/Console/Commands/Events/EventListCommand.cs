using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Events;

namespace Larasharp.App.Console.Commands.Events;

internal sealed class EventListCommand(string root) : ScopedCommand<EventDispatcher>(root, "event:list")
{
    protected override Task ExecuteAsync(EventDispatcher service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(JobCommands.EventListAsync(service, output, token));
}
