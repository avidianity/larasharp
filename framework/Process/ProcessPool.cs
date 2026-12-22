using System.Globalization;

namespace Larasharp.Framework.Process;

/// <summary>Configures a collection of named or indexed processes to execute concurrently.</summary>
public sealed class ProcessPool
{
    private readonly PendingProcess template;
    private readonly List<(string Key, PendingProcess Process)> entries = [];
    private readonly HashSet<string> keys = new(StringComparer.Ordinal);

    internal ProcessPool(PendingProcess template)
    {
        ArgumentNullException.ThrowIfNull(template);
        this.template = template;
    }

    internal IReadOnlyList<(string Key, PendingProcess Process)> Entries => entries;

    public ProcessPoolEntry As(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new ProcessPoolEntry(this, key, template);
    }

    public ProcessPool Command(string command) =>
        AddInternal(NextIndexKey(), template.Command(command));

    public ProcessPool WithArguments(string fileName, params string[] arguments) =>
        AddInternal(NextIndexKey(), template.WithArguments(fileName, arguments));

    public ProcessPool Add(PendingProcess process)
    {
        ArgumentNullException.ThrowIfNull(process);
        return AddInternal(NextIndexKey(), process);
    }

    public ProcessPool Add(string key, PendingProcess process)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(process);
        return AddInternal(key, process);
    }

    public ProcessPool Add(Func<PendingProcess, PendingProcess> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var built = configure(template);
        ArgumentNullException.ThrowIfNull(built);
        return AddInternal(NextIndexKey(), built);
    }

    public ProcessPool Add(string key, Func<PendingProcess, PendingProcess> configure)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(configure);
        var built = configure(template);
        ArgumentNullException.ThrowIfNull(built);
        return AddInternal(key, built);
    }

    internal ProcessPool AddInternal(string key, PendingProcess process)
    {
        if (!keys.Add(key))
            throw new ArgumentException($"A process with key '{key}' has already been added to the pool.", nameof(key));

        entries.Add((key, process));
        return this;
    }

    private string NextIndexKey() => entries.Count.ToString(CultureInfo.InvariantCulture);
}
