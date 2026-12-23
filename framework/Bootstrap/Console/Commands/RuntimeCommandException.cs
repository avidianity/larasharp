namespace Larasharp.Framework.Bootstrap.Console.Commands;

/// <summary>Command failure whose message is safe to print instead of the generic runtime failure text.</summary>
internal sealed class RuntimeCommandException(string message, Exception? innerException)
    : IOException(message, innerException)
{
    public RuntimeCommandException()
        : this("Runtime command failed.", innerException: null)
    {
    }

    public RuntimeCommandException(string message)
        : this(message, innerException: null)
    {
    }
}
