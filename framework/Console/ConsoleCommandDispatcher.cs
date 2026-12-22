using Larasharp.Framework.Console.Contracts;
using System.Reflection;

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
        where TCommand : ICommand
    {
        var attribute = typeof(TCommand).GetCustomAttribute<CommandSignatureAttribute>()
            ?? throw new InvalidOperationException($"Command type {typeof(TCommand).FullName} is missing {nameof(CommandSignatureAttribute)}.");
        var (name, _) = SignatureTokenizer.Tokenize(attribute.Signature);
        return runner.CallAsync(name, arguments, services, input, cancellationToken);
    }
}
