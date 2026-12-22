namespace Larasharp.Framework.Process;

/// <summary>Fluent builder for configuring a named entry inside a <see cref="ProcessPool"/>.</summary>
public sealed class ProcessPoolEntry
{
    private readonly ProcessPool pool;
    private readonly string key;
    private readonly PendingProcess pending;

    internal ProcessPoolEntry(ProcessPool pool, string key, PendingProcess pending)
    {
        this.pool = pool;
        this.key = key;
        this.pending = pending;
    }

    public ProcessPoolEntry Path(string path) => new(pool, key, pending.Path(path));

    public ProcessPoolEntry Env(IReadOnlyDictionary<string, string?> variables) => new(pool, key, pending.Env(variables));

    public ProcessPoolEntry Timeout(TimeSpan timeout) => new(pool, key, pending.Timeout(timeout));

    public ProcessPoolEntry IdleTimeout(TimeSpan timeout) => new(pool, key, pending.IdleTimeout(timeout));

    public ProcessPoolEntry Forever() => new(pool, key, pending.Forever());

    public ProcessPoolEntry Quietly() => new(pool, key, pending.Quietly());

    public ProcessPoolEntry Input(string input) => new(pool, key, pending.Input(input));

    public ProcessPool Command(string command) => pool.AddInternal(key, pending.Command(command));

    public ProcessPool WithArguments(string fileName, params string[] arguments) =>
        pool.AddInternal(key, pending.WithArguments(fileName, arguments));
}
