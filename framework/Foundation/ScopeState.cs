namespace Larasharp.Framework.Foundation;

/// <summary>Whether the application still serves an isolation scope.</summary>
internal enum ScopeState
{
    Open,
    Suspended,
    Ended,

    /// <summary>A request names no scope that exists, or more than one.</summary>
    Unknown,
}
