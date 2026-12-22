using System.Globalization;
using Larasharp.Framework.Process.Contracts;

namespace Larasharp.Framework.Process;

/// <summary>Thrown when an external process exceeds its configured execution or idle timeout.</summary>
public sealed class ProcessTimedOutException(string message, Exception? innerException)
    : TimeoutException(message, innerException)
{
    public ProcessTimedOutException()
        : this("The external process timed out.", innerException: null)
    {
    }

    public ProcessTimedOutException(string message)
        : this(message, innerException: null)
    {
    }

    public ProcessTimedOutException(
        string command,
        TimeSpan timeout,
        bool isIdleTimeout = false,
        IProcessResult? result = null)
        : this(FormatMessage(command, timeout, isIdleTimeout), innerException: null)
    {
        ArgumentNullException.ThrowIfNull(command);
        Command = command;
        Timeout = timeout;
        IsIdleTimeout = isIdleTimeout;
        Result = result;
    }

    public string? Command { get; }
    public TimeSpan? Timeout { get; }
    public bool IsIdleTimeout { get; }
    public IProcessResult? Result { get; }

    private static string FormatMessage(string command, TimeSpan timeout, bool isIdleTimeout)
    {
        var seconds = timeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        return isIdleTimeout
            ? $"The process \"{command}\" exceeded the idle timeout of {seconds} seconds."
            : $"The process \"{command}\" exceeded the timeout of {seconds} seconds.";
    }
}
