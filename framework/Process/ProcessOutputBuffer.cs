using System.Diagnostics;
using System.Text;

namespace Larasharp.Framework.Process;

internal sealed class ProcessOutputBuffer(Action<ProcessOutputType, string>? callback, bool quiet)
{
    private readonly Lock gate = new();
    private readonly StringBuilder stdout = new();
    private readonly StringBuilder stderr = new();
    private readonly List<Waiter> waiters = [];
    private int stdoutCursor;
    private int stderrCursor;
    private long lastActivityTimestamp = Stopwatch.GetTimestamp();
    private Exception? callbackError;
    private bool completed;
    private bool closed;

    /// <summary>Gets the first exception thrown by the user output callback, if any.</summary>
    public Exception? CallbackError => Volatile.Read(ref callbackError);

    public void Append(ProcessOutputType type, string chunk)
    {
        if (chunk.Length == 0)
            return;

        List<Waiter>? matched = null;
        lock (gate)
        {
            if (closed)
                return;

            var target = type == ProcessOutputType.Out ? stdout : stderr;
            target.Append(chunk);
            Volatile.Write(ref lastActivityTimestamp, Stopwatch.GetTimestamp());
            matched = MatchWaitersLocked(type, chunk);
        }

        if (matched is not null)
        {
            foreach (var waiter in matched)
                waiter.Signal.TrySetResult(true);
        }

        if (!quiet && callback is not null && CallbackError is null)
            InvokeCallback(type, chunk);
    }

    /// <summary>Stops accepting output once the result has been captured, even if readers are still attached.</summary>
    public void Close()
    {
        lock (gate)
            closed = true;
    }

    public string GetOutput()
    {
        lock (gate)
            return stdout.ToString();
    }

    public string GetErrorOutput()
    {
        lock (gate)
            return stderr.ToString();
    }

    public string GetLatestOutput()
    {
        lock (gate)
            return ReadCursorLocked(stdout, ref stdoutCursor);
    }

    public string GetLatestErrorOutput()
    {
        lock (gate)
            return ReadCursorLocked(stderr, ref stderrCursor);
    }

    public TimeSpan TimeSinceLastActivity() =>
        Stopwatch.GetElapsedTime(Volatile.Read(ref lastActivityTimestamp));

    public Task<bool> RegisterWaiter(Func<ProcessOutputType, string, bool> predicate)
    {
        lock (gate)
        {
            if (stdout.Length > 0 && predicate(ProcessOutputType.Out, stdout.ToString()))
                return Task.FromResult(true);

            if (stderr.Length > 0 && predicate(ProcessOutputType.Err, stderr.ToString()))
                return Task.FromResult(true);

            if (completed)
                return Task.FromResult(false);

            var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            waiters.Add(new Waiter(predicate, signal));
            return signal.Task;
        }
    }

    public void CompleteWaiters()
    {
        List<Waiter> pending;
        lock (gate)
        {
            completed = true;
            if (waiters.Count == 0)
                return;

            pending = [.. waiters];
            waiters.Clear();
        }

        foreach (var waiter in pending)
            waiter.Signal.TrySetResult(false);
    }

    private void InvokeCallback(ProcessOutputType type, string chunk)
    {
        try
        {
            callback!(type, chunk);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Keep draining the pipe so the child never blocks on a full buffer; the first failure surfaces from WaitAsync.
            Interlocked.CompareExchange(ref callbackError, error, null);
        }
    }

    private List<Waiter>? MatchWaitersLocked(ProcessOutputType type, string chunk)
    {
        if (waiters.Count == 0)
            return null;

        List<Waiter>? matched = null;
        for (var i = waiters.Count - 1; i >= 0; i--)
        {
            if (!waiters[i].Predicate(type, chunk))
                continue;

            matched ??= [];
            matched.Add(waiters[i]);
            waiters.RemoveAt(i);
        }

        return matched;
    }

    private static string ReadCursorLocked(StringBuilder builder, ref int cursor)
    {
        if (cursor >= builder.Length)
            return "";

        var chunk = builder.ToString(cursor, builder.Length - cursor);
        cursor = builder.Length;
        return chunk;
    }

    private sealed record Waiter(Func<ProcessOutputType, string, bool> Predicate, TaskCompletionSource<bool> Signal);
}
