using Larasharp.Framework.Process.Contracts;

namespace Larasharp.Framework.Process;

/// <summary>Default operating-system process runner backed by <see cref="System.Diagnostics.Process"/>.</summary>
public sealed class SystemProcessRunner : IProcessRunner
{
    public async Task<IProcessResult> RunAsync(
        PendingProcess process,
        Action<ProcessOutputType, string>? output = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(process);
        using var invoked = new InvokedProcess(process, output);
        return await invoked.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public IInvokedProcess Start(
        PendingProcess process,
        Action<ProcessOutputType, string>? output = null)
    {
        ArgumentNullException.ThrowIfNull(process);
        return new InvokedProcess(process, output);
    }
}
