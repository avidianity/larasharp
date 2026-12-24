using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using System.Collections.Concurrent;

namespace Larasharp.Tests.Support.Broadcasting;

/// <summary>Scope states that a test sets directly.</summary>
internal sealed class SettableStates : IScopeStates
{
    private int reads;

    internal ConcurrentDictionary<string, ScopeState> States { get; } = new(StringComparer.Ordinal);

    internal bool Fails { get; set; }

    internal int Reads => Volatile.Read(ref reads);

    public TimeSpan CheckInterval => TimeSpan.FromSeconds(5);

    public Task<Func<string, ScopeState>> ReadAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref reads);
        return Fails
            ? Task.FromException<Func<string, ScopeState>>(new TimeoutException())
            : Task.FromResult<Func<string, ScopeState>>(scope => States.GetValueOrDefault(scope, ScopeState.Open));
    }
}
