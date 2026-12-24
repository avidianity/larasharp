namespace Larasharp.Framework.Console.Contracts;

/// <summary>Runs any command of the application, built-in ones included, as the command line does.</summary>
public interface ICommandLine
{
    /// <summary>Runs a command in its own host and returns its exit code.</summary>
    /// <param name="arguments">The command name and its arguments.</param>
    /// <param name="output">Receives the normal output.</param>
    /// <param name="errorOutput">Receives the error output.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    Task<int> RunAsync(IReadOnlyList<string> arguments, TextWriter output, TextWriter errorOutput, CancellationToken cancellationToken = default);
}
