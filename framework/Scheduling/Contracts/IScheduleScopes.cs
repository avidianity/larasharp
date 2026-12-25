namespace Larasharp.Framework.Scheduling.Contracts;

/// <summary>Lists the isolation scopes of the application and runs scheduled work inside one of them.</summary>
internal interface IScheduleScopes
{
    /// <summary>Gets the word that the application uses for a scope, such as <c>tenant</c>.</summary>
    string Label { get; }

    /// <summary>Gets the most scopes that one scheduler works in at the same time.</summary>
    int MaxParallel { get; }

    /// <summary>Reads the scopes that exist now, also those that do not run work at the moment.</summary>
    Task<IReadOnlyList<ScheduleScope>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Runs work with the services of a scope. The work ran only when the result is <see cref="ScheduleScopeState.Active"/>.</summary>
    Task<ScheduleScopeState> RunAsync(ScheduleScope scope, Func<IServiceProvider, Task> work, CancellationToken cancellationToken);
}
