namespace Larasharp.Framework.Support;

/// <summary>
/// Marks an async flow whose outgoing work must not be traced, such as HTTP requests to URLs that carry a secret
/// in their path. The telemetry module drops every span started while a suppression scope is active.
/// </summary>
internal static class TelemetrySuppression
{
    private static readonly AsyncLocal<bool> Suppressed = new();

    internal static bool IsActive => Suppressed.Value;

    internal static IDisposable Begin()
    {
        var scope = new Scope(Suppressed.Value);
        Suppressed.Value = true;
        return scope;
    }

    private sealed class Scope(bool previous) : IDisposable
    {
        public void Dispose() => Suppressed.Value = previous;
    }
}
