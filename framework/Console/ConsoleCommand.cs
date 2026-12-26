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

    /// <summary>Runs any command and returns its exit code, which is 0 for a command without an exit code of its own.</summary>
    public static async Task<int> RunAsync(ICommand command, ConsoleContext context)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(context);
        if (command is ConsoleCommand consoleCommand)
            return await consoleCommand.ExecuteAsync(context).ConfigureAwait(false);
        await command.HandleAsync(context.Arguments, context.Output.Writer, context.CancellationToken).ConfigureAwait(false);
        return CommandExitCodes.Success;
    }

    /// <summary>Executes the command with structured I/O and returns a process exit code.</summary>
    public abstract Task<int> ExecuteAsync(ConsoleContext context);
}
