using Larasharp.Framework.Process.Contracts;

namespace Larasharp.Framework.Process;

/// <summary>Creates and executes fluent processes, sequential pipelines, and concurrent pools.</summary>
public sealed class ProcessFactory(IProcessRunner runner) : IProcessFactory
{
    private readonly IProcessRunner runner = runner ?? throw new ArgumentNullException(nameof(runner));

    public PendingProcess NewPendingProcess() => new(runner);

    public PendingProcess Path(string path) => NewPendingProcess().Path(path);

    public PendingProcess Env(IReadOnlyDictionary<string, string?> variables) => NewPendingProcess().Env(variables);

    public PendingProcess Timeout(TimeSpan timeout) => NewPendingProcess().Timeout(timeout);

    public PendingProcess IdleTimeout(TimeSpan timeout) => NewPendingProcess().IdleTimeout(timeout);

    public PendingProcess Forever() => NewPendingProcess().Forever();

    public PendingProcess Quietly() => NewPendingProcess().Quietly();

    public PendingProcess Input(string input) => NewPendingProcess().Input(input);

    public PendingProcess WithArguments(string fileName, params string[] arguments) =>
        NewPendingProcess().WithArguments(fileName, arguments);

    public Task<IProcessResult> RunAsync(
        string command,
        Action<ProcessOutputType, string>? output = null,
        CancellationToken cancellationToken = default) =>
        NewPendingProcess().RunAsync(command, output, cancellationToken);

    public Task<IProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<ProcessOutputType, string>? output = null,
        CancellationToken cancellationToken = default) =>
        NewPendingProcess().RunAsync(fileName, arguments, output, cancellationToken);

    public IInvokedProcess Start(
        string command,
        Action<ProcessOutputType, string>? output = null) =>
        NewPendingProcess().Start(command, output);

    public IInvokedProcess Start(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<ProcessOutputType, string>? output = null) =>
        NewPendingProcess().Start(fileName, arguments, output);

    public async Task<IProcessResult> PipeAsync(
        Action<ProcessPipe> configure,
        Action<ProcessOutputType, string>? output = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var pipe = new ProcessPipe(NewPendingProcess());
        configure(pipe);

        if (pipe.Steps.Count == 0)
            throw new InvalidOperationException("A process pipeline must contain at least one command.");

        IProcessResult? last = null;
        for (var i = 0; i < pipe.Steps.Count; i++)
        {
            var step = i == 0 ? pipe.Steps[i] : pipe.Steps[i].Input(last!.Output);
            last = await step.RunAsync(output, cancellationToken).ConfigureAwait(false);
            if (last.Failed)
                return last;
        }

        return last!;
    }

    public async Task<ProcessPoolResults> ConcurrentlyAsync(
        Action<ProcessPool> configure,
        Action<ProcessOutputType, string, string>? output = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var pool = new ProcessPool(NewPendingProcess());
        configure(pool);

        if (pool.Entries.Count == 0)
            return new ProcessPoolResults([], new Dictionary<string, IProcessResult>(StringComparer.Ordinal));

        var tasks = new Task<IProcessResult>[pool.Entries.Count];
        for (var i = 0; i < pool.Entries.Count; i++)
        {
            var (key, pending) = pool.Entries[i];
            Action<ProcessOutputType, string>? stepOutput = output is null
                ? null
                : (type, data) => output(type, data, key);
            tasks[i] = pending.RunAsync(stepOutput, cancellationToken);
        }

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var byKey = new Dictionary<string, IProcessResult>(pool.Entries.Count, StringComparer.Ordinal);
        for (var i = 0; i < pool.Entries.Count; i++)
            byKey[pool.Entries[i].Key] = results[i];

        return new ProcessPoolResults(results, byKey);
    }
}
