namespace Larasharp.Framework.Foundation;

/// <summary>Whether the application still serves an isolation scope.</summary>
internal enum ScopeState
{
    Open,
    Suspended,
    Ended,

    /// <summary>A request on a host that all scopes share names no scope that exists.</summary>
    Unknown,
}
