namespace Larasharp.Framework.Foundation.Isolation;

/// <summary>
/// An ambient value that belongs to the isolation scope that entered it.
/// Work of another scope inside the same flow does not see it, and work that returns to the first scope sees it again.
/// </summary>
public sealed class IsolatedFlow<T>
    where T : class
{
    private readonly AsyncLocal<Frame?> frames = new();

    /// <summary>Gets the value visible in the current scope.</summary>
    public T? Current
    {
        get
        {
            var scope = IsolationFlow.Current;
            for (var frame = frames.Value; frame is not null; frame = frame.Outer)
            {
                if (string.Equals(frame.Scope, scope, StringComparison.Ordinal))
                    return frame.Value;
            }

            return null;
        }
    }

    /// <summary>Sets the value for the current scope until the result is disposed.</summary>
    public IDisposable Enter(T? value) => Replace(new Frame(value, IsolationFlow.Current, frames.Value));

    /// <summary>Hides the values of every scope until the result is disposed.</summary>
    public IDisposable Suppress() => Replace(null);

    private Restore Replace(Frame? frame)
    {
        var previous = frames.Value;
        frames.Value = frame;
        return new Restore(frames, previous);
    }

    private sealed record Frame(T? Value, string? Scope, Frame? Outer);

    private sealed class Restore(AsyncLocal<Frame?> frames, Frame? previous) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
                frames.Value = previous;
        }
    }
}
