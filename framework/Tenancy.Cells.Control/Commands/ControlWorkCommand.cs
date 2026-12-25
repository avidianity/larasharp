using Larasharp.Framework.Console;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Operations;

namespace Larasharp.Framework.Tenancy.Commands;

[CommandSignature("control:work", "Run waiting operations, and continue the ones of a control process that died.")]
internal sealed class ControlWorkCommand(CentralDatabase central, OperationWorker worker, TimeProvider time) : ControlCommand(central)
{
    protected override async Task<int> RunAsync(ConsoleContext context)
    {
        try
        {
            while (true)
            {
                if (!await worker.TryRunNextAsync(context.Output, context.CancellationToken).ConfigureAwait(false))
                    await Task.Delay(OperationWorker.Pause, time, context.CancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            return CommandExitCodes.Success;
        }
    }
}
