using System.Collections.Concurrent;

namespace Larasharp.Tests.Support.Queue;

/// <summary>Records what jobs and listeners did in one test.</summary>
internal sealed class Journal
{
    private readonly ConcurrentQueue<string> entries = new();

    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Never { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public CancellationTokenSource Shutdown { get; } = new();

    public IReadOnlyList<string> Entries => [.. entries];

    public void Add(string entry) => entries.Enqueue(entry);
}
