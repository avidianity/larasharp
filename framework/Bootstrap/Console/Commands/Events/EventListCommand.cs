using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Events;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Events;

[CommandSignature("event:list {--event=}", "List discovered listeners.")]
internal sealed class EventListCommand(string root) : ScopedCommand<EventDispatcher>(root)
{
    protected override Task ExecuteAsync(EventDispatcher service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(JobCommands.EventListAsync(service, arguments.Get("event"), output, token));
}
