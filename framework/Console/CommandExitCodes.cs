namespace Larasharp.Framework.Console;

/// <summary>Standard exit codes returned by console commands.</summary>
public static class CommandExitCodes
{
    /// <summary>Indicates that the command completed successfully.</summary>
    public const int Success = 0;

    /// <summary>Indicates that the command failed during execution.</summary>
    public const int Failure = 1;

    /// <summary>Indicates that the command received invalid input or configuration.</summary>
    public const int Invalid = 2;

    /// <summary>Indicates that the command was interrupted by the user (Ctrl+C / SIGINT).</summary>
    public const int Interrupted = 130;
}
