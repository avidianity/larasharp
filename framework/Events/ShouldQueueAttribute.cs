namespace Larasharp.Framework.Events;

/// <summary>Marks a listener that runs on the queue. Queued listeners must tolerate running twice.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ShouldQueueAttribute : Attribute
{
    private int delaySeconds;
    private int tries = -1;
    private int maxExceptions;
    private int timeoutSeconds;

    /// <summary>Gets the queue connection name, or null for the default connection.</summary>
    public string? Connection { get; init; }

    /// <summary>Gets the queue name, or null for the connection's default queue.</summary>
    public string? Queue { get; init; }

    /// <summary>Gets the delay in seconds before the listener runs.</summary>
    public int DelaySeconds
    {
        get => delaySeconds;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            delaySeconds = value;
        }
    }

    /// <summary>Gets the maximum attempts (0 for unlimited), or negative when unset.</summary>
    public int Tries
    {
        get => tries;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            tries = value;
        }
    }

    /// <summary>Gets the maximum unhandled exceptions before the listener fails, or 0 for no separate limit.</summary>
    public int MaxExceptions
    {
        get => maxExceptions;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            maxExceptions = value;
        }
    }

    /// <summary>Gets the per-attempt timeout in seconds, or 0 to use the worker default.</summary>
    public int TimeoutSeconds
    {
        get => timeoutSeconds;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            timeoutSeconds = value;
        }
    }

    /// <summary>Gets a value indicating whether a timeout fails the listener immediately.</summary>
    public bool FailOnTimeout { get; init; }

    /// <summary>Gets a value indicating whether dispatch waits for the ambient transaction to commit. Defaults to true.</summary>
    public bool AfterCommit { get; init; } = true;

    internal int? ResolvedTries => tries >= 0 ? tries : null;

    internal int? ResolvedMaxExceptions => maxExceptions > 0 ? maxExceptions : null;

    internal int? ResolvedTimeoutSeconds => timeoutSeconds > 0 ? timeoutSeconds : null;
}
