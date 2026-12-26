namespace Larasharp.Framework.Console;

/// <summary>Stops a command with a message that is safe to print. The message of every other error goes only to the log.</summary>
public sealed class CommandFailedException(string message, Exception? innerException)
    : IOException(message, innerException)
{
    public CommandFailedException()
        : this("The command failed.", innerException: null)
    {
    }

    public CommandFailedException(string message)
        : this(message, innerException: null)
    {
    }
}
