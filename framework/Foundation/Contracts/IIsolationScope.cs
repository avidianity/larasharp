namespace Larasharp.Framework.Foundation.Contracts;

/// <summary>Identifies the active isolation scope for shared keys, or null when unscoped.</summary>
public interface IIsolationScope
{
    /// <summary>Gets the current isolation scope identifier, or null when none is active.</summary>
    string? Current { get; }
}
