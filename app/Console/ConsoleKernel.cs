using Larasharp.App.Console.Commands;
using Larasharp.Framework.Console;

namespace Larasharp.App.Console;

internal sealed class ConsoleKernel(string root)
{
    internal void Register(CommandRegistry line)
    {
        var handlers = new HostCommands(root);
        RuntimeCommands.Register(line, root);
        line.Register("contract:generate {file?}", CommandRegistry.Message(ContractCommand.Generate), handlers.Generate);
        line.Register("contract:check {--snapshot=} {--released=}", CommandRegistry.Message(ContractCommand.Check), handlers.Check);
        line.Register("serve {--urls=}", CommandRegistry.Message("serve"), handlers.Serve);
    }
}
