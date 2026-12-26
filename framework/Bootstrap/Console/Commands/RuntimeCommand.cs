using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Console.IO;
using System.Reflection;

namespace Larasharp.Framework.Bootstrap.Console.Commands;

internal abstract class RuntimeCommand : ICommand
{
    protected RuntimeCommand() => Declaration = GetType().GetCustomAttribute<CommandSignatureAttribute>()!;

    internal CommandSignatureAttribute Declaration { get; }
    internal ApplicationDefinition Definition { get; set; } = ApplicationDefinition.Create(typeof(RuntimeCommand).Assembly);

    /// <summary>Keeps standard output for the result of the command, and sends logs and other console output to standard error.</summary>
    internal virtual bool ReservesStandardOutput => false;

    public abstract Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken);

    /// <summary>Override this when the command also writes to standard error.</summary>
    internal virtual Task HandleAsync(Arguments arguments, ConsoleOutput output, CancellationToken cancellationToken) =>
        HandleAsync(arguments, output.Writer, cancellationToken);
}
