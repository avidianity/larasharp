using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Process.Contracts;

/// <summary>Represents a started external process running asynchronously.</summary>
public interface IInvokedProcess
{
    int? Id { get; }
    bool Running { get; }
    string Output();
    string ErrorOutput();
    string LatestOutput();
    string LatestErrorOutput();
    Task<IProcessResult> WaitAsync(CancellationToken cancellationToken = default);
    Task<IProcessResult> WaitUntilAsync(Func<ProcessOutputType, string, bool> predicate, CancellationToken cancellationToken = default);

    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Matches fluent invoked process termination API.")]
    void Stop(bool entireProcessTree = true);
}
