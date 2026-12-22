using System.Collections.ObjectModel;
using Larasharp.Framework.Process.Contracts;

namespace Larasharp.Framework.Process;

/// <summary>Holds the results of a concurrent process pool execution indexed by key or position.</summary>
public sealed class ProcessPoolResults
{
    private readonly IReadOnlyList<IProcessResult> ordered;
    private readonly ReadOnlyDictionary<string, IProcessResult> byKey;

    internal ProcessPoolResults(
        IReadOnlyList<IProcessResult> ordered,
        IReadOnlyDictionary<string, IProcessResult> byKey)
    {
        this.ordered = ordered;
        this.byKey = new ReadOnlyDictionary<string, IProcessResult>(
            new Dictionary<string, IProcessResult>(byKey, StringComparer.Ordinal));
    }

    public IProcessResult this[string key]
    {
        get
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            return byKey[key];
        }
    }

    public IProcessResult this[int index] => ordered[index];

    public int Count => ordered.Count;

    public IReadOnlyList<IProcessResult> All => ordered;

    public bool Successful => ordered.All(result => result.Successful);

    public bool Failed => !Successful;

    public bool ContainsKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return byKey.ContainsKey(key);
    }
}
