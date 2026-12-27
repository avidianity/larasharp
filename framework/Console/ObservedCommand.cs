using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Console;

internal static class ObservedCommand
{
    internal static Task<int> RunAsync(
        IReadOnlyCollection<ICommandObserver> observers,
        string command,
        IReadOnlyList<string> arguments,
        Func<Task<int>> run,
        CancellationToken cancellationToken,
        bool recordTelemetry = true)
    {
        return recordTelemetry
            ? ConsoleTelemetry.ExecuteAsync(command, ExecuteAsync)
            : ExecuteAsync();

        async Task<int> ExecuteAsync()
        {
            foreach (var observer in observers)
                await observer.StartingAsync(command, arguments, cancellationToken).ConfigureAwait(false);
            var exitCode = await run().ConfigureAwait(false);
            foreach (var observer in observers)
                await observer.FinishedAsync(command, arguments, exitCode, cancellationToken).ConfigureAwait(false);
            return exitCode;
        }
    }
}
