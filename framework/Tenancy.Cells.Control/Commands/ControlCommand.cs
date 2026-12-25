using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;

namespace Larasharp.Framework.Tenancy.Commands;

/// <summary>A command of the control tool. It prints refusals and database failures without connection details.</summary>
internal abstract class ControlCommand(ControlDatabase central) : ConsoleCommand
{
    protected ControlDatabase Central => central;

    public sealed override async Task<int> ExecuteAsync(ConsoleContext context)
    {
        try
        {
            return await RunAsync(context).ConfigureAwait(false);
        }
        catch (Exception error) when (central.Explain(error) is { } reason)
        {
            context.Output.Error(reason);
            return CommandExitCodes.Failure;
        }
    }

    protected abstract Task<int> RunAsync(ConsoleContext context);
}
