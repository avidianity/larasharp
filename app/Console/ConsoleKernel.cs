using Larasharp.App.Console.Commands;
using Larasharp.Framework.Console;

namespace Larasharp.App.Console;

internal sealed class ConsoleKernel
{
    private readonly CommandRegistry line;

    internal ConsoleKernel(string root)
    {
        line = CommandRegistry.Create(root);
        var handlers = new HostCommands(root);
        RuntimeCommands.Register(line, root);
        line.Register("contract:generate {file?}", CommandRegistry.Message(ContractCommand.Generate), handlers.Generate);
        line.Register("contract:check {--snapshot=} {--released=}", CommandRegistry.Message(ContractCommand.Check), handlers.Check);
        line.Register("serve {--urls=}", CommandRegistry.Message("serve"), handlers.Serve);
    }

    internal Task<int> RunAsync(string[] args, TextWriter output, TextWriter error) =>
        line.RunAsync(args, output, error);
}
