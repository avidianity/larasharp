using Larasharp.Framework.Foundation.Isolation;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Foundation;

/// <summary>Tracks the ambient transaction active in the current asynchronous flow.</summary>
/// <remarks>A transaction belongs to the isolation scope that opened it, for example to one tenant. Work of another scope does not see it.</remarks>
public static class AmbientTransaction
{
    private static readonly IsolatedFlow<ITransactionContext> Active = new();

    /// <summary>Gets the active ambient transaction, if any.</summary>
    public static ITransactionContext? Current => Active.Current;

    /// <summary>Binds a transaction context for the current asynchronous flow until disposed.</summary>
    public static IDisposable Enter(ITransactionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Active.Enter(context);
    }

    /// <summary>Temporarily hides any active ambient transaction until disposed.</summary>
    public static IDisposable Suppress() => Active.Suppress();
}
