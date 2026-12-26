using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Console;

/// <summary>Scoped <see cref="ICommandDispatcher"/> backed by <see cref="ConsoleCommandRunner"/>.</summary>
public sealed class ConsoleCommandDispatcher(ConsoleCommandRunner runner, IServiceProvider services) : ICommandDispatcher
{
    private readonly ConsoleCommandRunner runner = runner ?? throw new ArgumentNullException(nameof(runner));
    private readonly IServiceProvider services = services ?? throw new ArgumentNullException(nameof(services));

    /// <inheritdoc />
    public Task<CommandResult> CallAsync(
        string command,
        IReadOnlyList<string>? arguments = null,
        TextReader? input = null,
        CancellationToken cancellationToken = default) =>
        runner.CallAsync(command, arguments, services, input, cancellationToken);

    /// <inheritdoc />
    public Task<CommandResult> CallAsync<TCommand>(
        IReadOnlyList<string>? arguments = null,
        TextReader? input = null,
        CancellationToken cancellationToken = default)
        where TCommand : ICommand =>
        CallAsync(CommandSignatureAttribute.Of(typeof(TCommand)).Name, arguments, input, cancellationToken);
}
