using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Process.Contracts;

/// <summary>Represents the outcome of a completed external process execution.</summary>
public interface IProcessResult
{
    string Command { get; }
    bool Successful { get; }
    bool Failed { get; }
    int ExitCode { get; }
    string Output { get; }
    string ErrorOutput { get; }
    bool SeeInOutput(string text);
    bool SeeInErrorOutput(string text);

    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Matches fluent process result assertion API.")]
    IProcessResult Throw();

    IProcessResult ThrowIf(bool condition);
}
