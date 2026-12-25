using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Scheduling.Contracts;
using System.Collections.Concurrent;

namespace Larasharp.Tests.Support.Scheduling;

/// <summary>
/// Stores missed tasks in memory, for all schedulers of a test.
/// It looks at the token after its change, like a database client that is cancelled while the server commits.
/// </summary>
internal sealed class MemoryMissedTasks : IMissedTasks, IServiceProviderModule
{
    private readonly ConcurrentDictionary<(string Scope, string Task), DateTimeOffset> tasks = new();

    internal IReadOnlyCollection<(string Scope, string Task)> Stored => [.. tasks.Keys];

    /// <summary>Gets or sets a failure of the next calls that store a task.</summary>
    internal Exception? Failure { get; set; }

    /// <summary>Gets or sets an action after each change of the store.</summary>
    internal Action? OnChanged { get; set; }

    public void Register(IServiceCollection services) => services.AddSingleton<IMissedTasks>(this);

    public Task<ILookup<string, string>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult(tasks.Keys.ToLookup(static key => key.Scope, static key => key.Task, StringComparer.Ordinal));

    public Task AddAsync(string scope, string task, DateTimeOffset dueAt, CancellationToken cancellationToken)
    {
        if (Failure is not null)
            return Task.FromException(Failure);
        tasks.AddOrUpdate((scope, task), dueAt, (_, stored) => stored > dueAt ? stored : dueAt);
        OnChanged?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public Task<DateTimeOffset?> TakeAsync(string scope, string task, CancellationToken cancellationToken)
    {
        DateTimeOffset? taken = tasks.TryRemove((scope, task), out var dueAt) ? dueAt : null;
        OnChanged?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(taken);
    }
}
