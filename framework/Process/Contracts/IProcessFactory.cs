namespace Larasharp.Framework.Process.Contracts;

/// <summary>Creates, runs, pipes, and coordinates external processes.</summary>
public interface IProcessFactory
{
    PendingProcess NewPendingProcess();
    PendingProcess Path(string path);
    PendingProcess Env(IReadOnlyDictionary<string, string?> variables);
    PendingProcess Timeout(TimeSpan timeout);
    PendingProcess IdleTimeout(TimeSpan timeout);
    PendingProcess Forever();
    PendingProcess Quietly();
    PendingProcess Input(string input);
    PendingProcess WithArguments(string fileName, params string[] arguments);

    Task<IProcessResult> RunAsync(
        string command,
        Action<ProcessOutputType, string>? output = null,
        CancellationToken cancellationToken = default);

    Task<IProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<ProcessOutputType, string>? output = null,
        CancellationToken cancellationToken = default);

    IInvokedProcess Start(
        string command,
        Action<ProcessOutputType, string>? output = null);

    IInvokedProcess Start(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<ProcessOutputType, string>? output = null);

    Task<IProcessResult> PipeAsync(
        Action<ProcessPipe> configure,
        Action<ProcessOutputType, string>? output = null,
        CancellationToken cancellationToken = default);

    Task<ProcessPoolResults> ConcurrentlyAsync(
        Action<ProcessPool> configure,
        Action<ProcessOutputType, string, string>? output = null,
        CancellationToken cancellationToken = default);
}
