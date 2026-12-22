using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.Framework.Bootstrap.Console.Commands;

internal abstract class RuntimeCommand(string signature) : ICommand
{
    public string Signature { get; } = signature;
    public string Description => RuntimeCommands.Message(Signature.Split(' ', 2)[0]);
    internal ApplicationDefinition Definition { get; set; } = ApplicationDefinition.Create(typeof(RuntimeCommand).Assembly);

    public abstract Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken);
}
