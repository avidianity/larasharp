using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Foundation.Isolation;

/// <summary>Represents an application without isolation scopes.</summary>
public sealed class NullIsolationScope : IIsolationScope
{
    private NullIsolationScope()
    {
    }

    /// <summary>Gets the shared unscoped instance.</summary>
    public static NullIsolationScope Instance { get; } = new();

    /// <summary>Gets the absent scope identifier.</summary>
    public string? Current => null;

    /// <summary>Returns a callback that runs without changing scopes.</summary>
    public Func<Func<Task>, Task> Capture() => static work => work();
}
