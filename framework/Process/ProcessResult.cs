using Larasharp.Framework.Process.Contracts;

namespace Larasharp.Framework.Process;

/// <summary>Immutable result of a completed external process execution.</summary>
public sealed class ProcessResult : IProcessResult
{
    public ProcessResult(string command, int exitCode, string output, string errorOutput)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(errorOutput);

        Command = command;
        ExitCode = exitCode;
        Output = output;
        ErrorOutput = errorOutput;
    }

    public string Command { get; }
    public int ExitCode { get; }
    public string Output { get; }
    public string ErrorOutput { get; }
    public bool Successful => ExitCode == 0;
    public bool Failed => ExitCode != 0;

    public bool SeeInOutput(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Output.Contains(text, StringComparison.Ordinal);
    }

    public bool SeeInErrorOutput(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return ErrorOutput.Contains(text, StringComparison.Ordinal);
    }

    public IProcessResult Throw()
    {
        if (Failed)
            throw new ProcessFailedException(this);

        return this;
    }

    public IProcessResult ThrowIf(bool condition) => condition ? Throw() : this;
}
