namespace Larasharp.Framework.Console;

/// <summary>Captures the exit code and buffered output of a programmatic command invocation.</summary>
public sealed record CommandResult(int ExitCode, string Output, string Error)
{
    /// <summary>Gets a value indicating whether the command exited with <see cref="CommandExitCodes.Success"/>.</summary>
    public bool Succeeded => ExitCode == CommandExitCodes.Success;
}
