namespace Larasharp.Framework.Console.Contracts;

/// <summary>Invokes registered console commands programmatically and captures their exit code and output.</summary>
public interface ICommandDispatcher
{
    /// <summary>Runs a registered command by name or alias.</summary>
    Task<CommandResult> CallAsync(
        string command,
        IReadOnlyList<string>? arguments = null,
        TextReader? input = null,
        CancellationToken cancellationToken = default);

    /// <summary>Runs a registered command type annotated with <see cref="CommandSignatureAttribute"/>.</summary>
    Task<CommandResult> CallAsync<TCommand>(
        IReadOnlyList<string>? arguments = null,
        TextReader? input = null,
        CancellationToken cancellationToken = default)
        where TCommand : ICommand;
}
