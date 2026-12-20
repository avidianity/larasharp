using Larasharp.Framework.Console;
using Larasharp.Framework.Logging;

namespace Larasharp.App.Console.Commands.Logging;

internal sealed class PailCommand(string root) : ScopedCommand<LogFiles>(root, "pail")
{
    protected override Task ExecuteAsync(LogFiles service, Arguments arguments, TextWriter output, CancellationToken token) =>
        service.PailAsync(output, token);
}
