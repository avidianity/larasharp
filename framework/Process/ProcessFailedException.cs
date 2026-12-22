using System.Globalization;
using Larasharp.Framework.Process.Contracts;

namespace Larasharp.Framework.Process;

/// <summary>Thrown when an external process exits with a non-zero status code and the caller requires success.</summary>
public sealed class ProcessFailedException(string message, Exception? innerException)
    : Exception(message, innerException)
{
    public ProcessFailedException()
        : this("The external process failed.", innerException: null)
    {
    }

    public ProcessFailedException(string message)
        : this(message, innerException: null)
    {
    }

    public ProcessFailedException(IProcessResult result)
        : this(FormatMessage(result), innerException: null)
    {
        Result = result;
    }

    public IProcessResult? Result { get; }

    private static string FormatMessage(IProcessResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var exitCode = result.ExitCode.ToString(CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(result.ErrorOutput))
            return $"The command \"{result.Command}\" failed with exit code {exitCode}.";

        return $"The command \"{result.Command}\" failed with exit code {exitCode}.\nError Output:\n{result.ErrorOutput}";
    }
}
