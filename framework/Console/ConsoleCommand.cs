using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Console.IO;

namespace Larasharp.Framework.Console;

/// <summary>Optional base class for console commands returning explicit exit codes with formatted I/O helpers.</summary>
public abstract class ConsoleCommand : ICommand
{
    /// <inheritdoc />
    public async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(output);
        var consoleOutput = new ConsoleOutput(output);
        var context = new ConsoleContext(
            arguments,
            consoleOutput,
            new ConsoleInput(TextReader.Null, output, interactive: false),
            cancellationToken: cancellationToken);
        await ExecuteAsync(context).ConfigureAwait(false);
    }

    /// <summary>Executes the command with structured I/O and returns a process exit code.</summary>
    public abstract Task<int> ExecuteAsync(ConsoleContext context);
}
