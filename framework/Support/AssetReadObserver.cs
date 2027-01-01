using System.ComponentModel;

namespace Larasharp.Framework.Support;

/// <summary>
/// Zero-dependency ambient hook notified when framework loaders read SQL, localization, or settings files from disk.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class AssetReadObserver
{
    private static readonly Lock Gate = new();
    private static Action<string>? activeHandler;

    /// <summary>Notifies the active observer that <paramref name="path"/> was read.</summary>
    public static void Notify(string? path)
    {
        var handler = Volatile.Read(ref activeHandler);
        if (handler is not null && !string.IsNullOrWhiteSpace(path))
            handler(path);
    }

    /// <summary>Subscribes <paramref name="handler"/> for the lifetime of the returned scope.</summary>
    public static IDisposable Subscribe(Action<string> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Action<string>? previous;
        lock (Gate)
        {
            previous = activeHandler;
            Volatile.Write(ref activeHandler, handler);
        }

        return new Subscription(handler, previous);
    }

    private sealed class Subscription(Action<string> installed, Action<string>? previous) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
                return;

            lock (Gate)
            {
                if (ReferenceEquals(activeHandler, installed))
                    Volatile.Write(ref activeHandler, previous);
            }
        }
    }
}
