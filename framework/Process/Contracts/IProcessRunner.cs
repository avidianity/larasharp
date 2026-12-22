namespace Larasharp.Framework.Process.Contracts;

/// <summary>Pluggable execution seam that starts and runs configured processes.</summary>
public interface IProcessRunner
{
    Task<IProcessResult> RunAsync(
        PendingProcess process,
        Action<ProcessOutputType, string>? output = null,
        CancellationToken cancellationToken = default);

    IInvokedProcess Start(
        PendingProcess process,
        Action<ProcessOutputType, string>? output = null);
}
