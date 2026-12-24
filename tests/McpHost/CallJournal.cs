namespace Larasharp.Tests.McpHost;

/// <summary>Records what tools observed, for assertions.</summary>
internal sealed class CallJournal
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Gets a signal that keeps the progress tool open, because clients drop progress that arrives after the result.</summary>
    public TaskCompletionSource ProgressSeen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Canceled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
