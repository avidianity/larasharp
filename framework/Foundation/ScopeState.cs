namespace Larasharp.Framework.Foundation;

/// <summary>Whether the application still serves an isolation scope.</summary>
internal enum ScopeState
{
    Open,
    Suspended,
    Ended,
}
