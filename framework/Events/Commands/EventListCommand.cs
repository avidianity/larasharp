using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Events.Commands;

[CommandSignature("event:list {--event=}", "List discovered listeners.")]
internal sealed class EventListCommand(EventDispatcher events) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        CommandCheck.SucceedsAsync(EventCommands.ListAsync(events, arguments.Get("event"), output, cancellationToken));
}
