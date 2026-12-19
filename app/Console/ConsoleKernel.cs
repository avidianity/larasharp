using Larasharp.App.Console.Commands;
using Larasharp.Framework.Console;

namespace Larasharp.App.Console;

internal sealed class ConsoleKernel(string root)
{
    internal void Register(CommandLine line)
    {
        var handlers = new HostCommands(root);
        RuntimeCommands.Register(line, root);
        line.Register("contract:generate {file?}", CommandLine.Message(ContractCommand.Generate), handlers.Generate);
        line.Register("contract:check {--snapshot=} {--released=}", CommandLine.Message(ContractCommand.Check), handlers.Check);
        line.Register("serve {--urls=}", CommandLine.Message("serve"), handlers.Serve);
    }
}
