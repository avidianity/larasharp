using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Tests.Support.Core;

namespace Larasharp.Tests.Support.Scheduling;

/// <summary>One isolation scope whose state the test changes, as one installation sees it.</summary>
internal sealed class OneScheduleScope(IServiceProvider services) : IScheduleScopes
{
    internal const string Key = "one";

    internal SettableScope Isolation { get; } = new();

    /// <summary>Gets or sets the state in the list.</summary>
    internal ScheduleScopeState State { get; set; } = ScheduleScopeState.Active;

    /// <summary>Gets or sets the state when a task starts, or null when it is the one of the list.</summary>
    internal ScheduleScopeState? StateAtStart { get; set; }

    public string Label => "scope";

    public int MaxParallel => 1;

    public Task<IReadOnlyList<ScheduleScope>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ScheduleScope>>([new ScheduleScope(Key, Key, "UTC", State)]);

    public async Task<ScheduleScopeState> RunAsync(ScheduleScope scope, Func<IServiceProvider, Task> work, CancellationToken cancellationToken)
    {
        if ((StateAtStart ?? State) is var state && state != ScheduleScopeState.Active)
            return state;
        Isolation.Current = Key;
        var enter = Isolation.Capture();
        Isolation.Current = null;
        await enter(() => work(services)).ConfigureAwait(false);
        return ScheduleScopeState.Active;
    }
}
