namespace Larasharp.Framework.Console.Contracts;

/// <summary>Is told when a command starts and ends. Register it in the container, or attach it with <see cref="CommandRegistry.UseObserver"/>.</summary>
public interface ICommandObserver
{
    /// <summary>Runs before the command. An exception stops the command.</summary>
    Task StartingAsync(string command, IReadOnlyList<string> arguments, CancellationToken cancellationToken);

    /// <summary>Runs after a command that returned an exit code. It does not run after an exception.</summary>
    Task FinishedAsync(string command, IReadOnlyList<string> arguments, int exitCode, CancellationToken cancellationToken);
}
