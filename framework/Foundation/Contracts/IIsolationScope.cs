namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Identifies the active isolation scope for shared keys, or null when unscoped.</summary>
public interface IIsolationScope
{
    /// <summary>Gets the current isolation scope identifier, or null when none is active.</summary>
    string? Current { get; }

    /// <summary>Remembers the current scope, and returns a function that runs work in it from any other flow.</summary>
    /// <remarks>Work that outlives its caller has lost the caller's scope, so it must run through this function.</remarks>
    Func<Func<Task>, Task> Capture();

    /// <summary>Keeps the work of the current scope open until the result is disposed, for work that starts a moment later.</summary>
    internal IDisposable? Hold() => null;
}
