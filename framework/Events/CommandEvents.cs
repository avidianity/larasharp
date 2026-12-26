using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Console.Events;
using Larasharp.Framework.Events.Contracts;

namespace Larasharp.Framework.Events;

/// <summary>Dispatches <see cref="CommandStarting"/> and <see cref="CommandFinished"/> around a command.</summary>
internal sealed class CommandEvents(IEventDispatcher events) : ICommandObserver
{
    public Task StartingAsync(string command, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        events.DispatchAsync(new CommandStarting(command, arguments), cancellationToken);

    public Task FinishedAsync(string command, IReadOnlyList<string> arguments, int exitCode, CancellationToken cancellationToken) =>
        events.DispatchAsync(new CommandFinished(command, arguments, exitCode), cancellationToken);
}
