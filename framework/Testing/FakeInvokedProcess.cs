using Larasharp.Framework.Process;
using Larasharp.Framework.Process.Contracts;

namespace Larasharp.Framework.Testing;

internal sealed class FakeInvokedProcess(int id, IProcessResult result) : IInvokedProcess
{
    private readonly Lock gate = new();
    private int outputCursor;
    private int errorCursor;
    private bool running = true;

    public int? Id { get; } = id;

    public bool Running
    {
        get
        {
            lock (gate)
                return running;
        }
    }

    public string Output() => result.Output;

    public string ErrorOutput() => result.ErrorOutput;

    public string LatestOutput()
    {
        lock (gate)
            return ReadCursor(result.Output, ref outputCursor);
    }

    public string LatestErrorOutput()
    {
        lock (gate)
            return ReadCursor(result.ErrorOutput, ref errorCursor);
    }

    public Task<IProcessResult> WaitAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MarkStopped();
        return Task.FromResult(result);
    }

    public Task<IProcessResult> WaitUntilAsync(
        Func<ProcessOutputType, string, bool> predicate,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        cancellationToken.ThrowIfCancellationRequested();

        var matched = (result.Output.Length > 0 && predicate(ProcessOutputType.Out, result.Output))
            || (result.ErrorOutput.Length > 0 && predicate(ProcessOutputType.Err, result.ErrorOutput));

        if (!matched)
            MarkStopped();

        return Task.FromResult(result);
    }

    public void Stop(bool entireProcessTree = true) => MarkStopped();

    private void MarkStopped()
    {
        lock (gate)
            running = false;
    }

    private static string ReadCursor(string source, ref int cursor)
    {
        if (cursor >= source.Length)
            return "";

        var chunk = source[cursor..];
        cursor = source.Length;
        return chunk;
    }
}
