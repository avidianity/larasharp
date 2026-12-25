using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Framework.Tenancy.Cells;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Uses the real store, and causes trouble before one of the next calls of one scheduler.</summary>
internal sealed class UnreliableMissedTasks : IServiceProviderModule, IMissedTasks
{
    private CellMissedTasks? store;
    private int calls;
    private int troubledCall;
    private Action trouble = static () => { };

    public void Register(IServiceCollection services)
    {
        services.AddSingleton<CellMissedTasks>();
        services.AddSingleton<IMissedTasks>(provider =>
        {
            store = provider.GetRequiredService<CellMissedTasks>();
            return this;
        });
    }

    /// <summary>Runs an action before the call with this number, counted from now. Zero means no trouble.</summary>
    internal void Expect(int call, Action action) => (calls, troubledCall, trouble) = (0, call, action);

    public Task<ILookup<string, string>> ListAsync(CancellationToken cancellationToken) => Next().ListAsync(cancellationToken);

    public Task AddAsync(string scope, string task, DateTimeOffset dueAt, CancellationToken cancellationToken) =>
        Next().AddAsync(scope, task, dueAt, cancellationToken);

    public Task<DateTimeOffset?> TakeAsync(string scope, string task, CancellationToken cancellationToken) => Next().TakeAsync(scope, task, cancellationToken);

    private CellMissedTasks Next()
    {
        if (Interlocked.Increment(ref calls) == troubledCall)
            trouble();
        return store!;
    }
}
