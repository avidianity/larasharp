namespace Larasharp.Framework.Scheduling.Contracts;

/// <summary>
/// Stores the tasks that were due while their isolation scope was held. All schedulers of an application share the store.
/// Without this service, a held scope skips its tasks.
/// </summary>
internal interface IMissedTasks
{
    /// <summary>Reads the names of the stored tasks of each scope.</summary>
    Task<ILookup<string, string>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Stores a task once for each scope. A second call only moves the due time forward.</summary>
    Task AddAsync(string scope, string task, DateTimeOffset dueAt, CancellationToken cancellationToken);

    /// <summary>Removes a task and returns its last due time. Only one caller gets it, and any other caller gets null.</summary>
    Task<DateTimeOffset?> TakeAsync(string scope, string task, CancellationToken cancellationToken);
}
