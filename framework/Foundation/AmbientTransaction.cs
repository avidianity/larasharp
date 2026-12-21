using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Foundation;

/// <summary>Tracks the ambient transaction active in the current asynchronous flow.</summary>
public static class AmbientTransaction
{
    private static readonly AsyncLocal<ITransactionContext?> Active = new();

    /// <summary>Gets the active ambient transaction, if any.</summary>
    public static ITransactionContext? Current => Active.Value;

    /// <summary>Binds a transaction context for the current asynchronous flow until disposed.</summary>
    public static IDisposable Enter(ITransactionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var previous = Active.Value;
        Active.Value = context;
        return new Scope(previous);
    }

    private sealed class Scope(ITransactionContext? previous) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            Active.Value = previous;
        }
    }
}
