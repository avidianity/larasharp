using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Foundation.Isolation;

/// <summary>
/// Holds the isolation scope of each asynchronous flow for the values that <see cref="IsolatedFlow{T}"/> keeps apart.
/// Only a package that changes the scope inside a flow sets it, so it is null in every other application.
/// </summary>
public static class IsolationFlow
{
    /// <summary>The key in the items of a request that holds the scope of that request.</summary>
    public static readonly object RequestItem = new();
    private static readonly AsyncLocal<Frame?> Scope = new();
    private static readonly ConditionalWeakTable<Exception, string> Failures = new();

    /// <summary>Gets the isolation scope of this asynchronous flow.</summary>
    public static string? Current => Scope.Value?.Value;

    /// <summary>Enters a scope until disposal restores the previous scope.</summary>
    /// <remarks>The flow that enters must dispose in reverse order. Child flows retain their captured frames.</remarks>
    public static IDisposable Enter(string? scope)
    {
        var frame = new Frame(scope, Scope.Value);
        Scope.Value = frame;
        return new Restore(frame);
    }

    private sealed record Frame(string? Value, Frame? Previous)
    {
        internal bool Holds(Frame frame) => ReferenceEquals(this, frame) || Previous?.Holds(frame) == true;
    }

    private sealed class Restore(Frame frame) : IDisposable
    {
        private volatile bool disposed;

        public void Dispose()
        {
            if (ReferenceEquals(Scope.Value, frame))
            {
                Scope.Value = frame.Previous;
                disposed = true;
            }
            else if (!disposed || Scope.Value?.Holds(frame) == true)
            {
                throw new InvalidOperationException("Dispose isolation scopes in reverse order in the flow that entered them.");
            }
        }
    }

    /// <summary>Remembers the innermost scope that an error leaves, because it is often reported outside. Returns false to act as an exception filter.</summary>
    public static bool Remember(Exception error, string? scope)
    {
        if (scope is not null)
            Failures.TryAdd(error, scope);
        return false;
    }

    /// <summary>Gives the scope of an error to the error that replaces it.</summary>
    internal static void CopyScope(Exception error, Exception replacement)
    {
        if (Failures.TryGetValue(error, out var scope))
            Failures.TryAdd(replacement, scope);
    }

    /// <summary>Adds the scope of an error to the key that limits how often it is reported.</summary>
    public static string ReportKey(Exception error, string key) =>
        (Failures.TryGetValue(error, out var scope) ? scope : Current) is { } found ? $"{found}|{key}" : key;
}
