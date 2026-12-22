using System.Security.Cryptography;

namespace Larasharp.Framework.Support;

public sealed class Lottery
{
    private static readonly AsyncLocal<Func<bool>?> OverrideFactory = new();

    private readonly Func<bool> draw;
    private Action? winnerAction;
    private Action? loserAction;

    private Lottery(Func<bool> draw) => this.draw = draw;

    public static Lottery Odds(int chances, int outOf)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(chances);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(outOf, 0);
        if (chances > outOf)
            throw new ArgumentOutOfRangeException(nameof(chances), chances, "Chances cannot exceed outOf.");

        return new Lottery(() => chances > 0 && (chances == outOf || RandomNumberGenerator.GetInt32(outOf) < chances));
    }

    public static Lottery Odds(double probability)
    {
        if (double.IsNaN(probability) || probability is < 0.0 or > 1.0)
            throw new ArgumentOutOfRangeException(nameof(probability), probability, "Probability must be between 0 and 1.");

        return new Lottery(() => probability > 0.0 && (probability >= 1.0 || NextDouble() < probability));
    }

    public Lottery Winner(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        winnerAction = callback;
        return this;
    }

    public Lottery Loser(Action callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        loserAction = callback;
        return this;
    }

    public bool Choose()
    {
        var won = Draw();
        if (won)
            winnerAction?.Invoke();
        else
            loserAction?.Invoke();
        return won;
    }

    public IReadOnlyList<bool> Choose(int times)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(times);
        var results = new bool[times];
        for (var i = 0; i < times; i++)
            results[i] = Choose();
        return results;
    }

    public T Choose<T>(Func<T> winner, Func<T> loser)
    {
        ArgumentNullException.ThrowIfNull(winner);
        ArgumentNullException.ThrowIfNull(loser);
        return Draw() ? winner() : loser();
    }

    public IReadOnlyList<T> Choose<T>(int times, Func<T> winner, Func<T> loser)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(times);
        ArgumentNullException.ThrowIfNull(winner);
        ArgumentNullException.ThrowIfNull(loser);
        var results = new T[times];
        for (var i = 0; i < times; i++)
            results[i] = Choose(winner, loser);
        return results;
    }

    public async Task<bool> ChooseAsync(
        Func<CancellationToken, Task> winner,
        Func<CancellationToken, Task>? loser = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(winner);
        var won = Draw();
        if (won)
            await winner(cancellationToken).ConfigureAwait(false);
        else if (loser is not null)
            await loser(cancellationToken).ConfigureAwait(false);
        return won;
    }

    public Task<T> ChooseAsync<T>(
        Func<CancellationToken, Task<T>> winner,
        Func<CancellationToken, Task<T>> loser,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(winner);
        ArgumentNullException.ThrowIfNull(loser);
        return Draw() ? winner(cancellationToken) : loser(cancellationToken);
    }

    public static IDisposable AlwaysWin() => Fix(() => true);

    public static IDisposable AlwaysLose() => Fix(() => false);

    public static IDisposable ForceResultSequence(IEnumerable<bool> sequence, Func<bool>? whenMissing = null)
    {
        ArgumentNullException.ThrowIfNull(sequence);
        var queue = new Queue<bool>(sequence);
        var gate = new Lock();
        return Fix(() =>
        {
            lock (gate)
            {
                if (queue.Count > 0)
                    return queue.Dequeue();
            }
            return whenMissing is not null ? whenMissing() : false;
        });
    }

    public static IDisposable Fix(Func<bool> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var previous = OverrideFactory.Value;
        OverrideFactory.Value = factory;
        return new OverrideScope(previous);
    }

    public static void DetermineResultsNormally() => OverrideFactory.Value = null;

    private bool Draw() => OverrideFactory.Value is { } factory ? factory() : draw();

    private static double NextDouble() =>
        RandomNumberGenerator.GetInt32(int.MaxValue) / (double)int.MaxValue;

    private sealed class OverrideScope(Func<bool>? previous) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
                OverrideFactory.Value = previous;
        }
    }
}
