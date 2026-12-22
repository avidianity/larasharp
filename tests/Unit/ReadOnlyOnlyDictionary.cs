using System.Collections;

namespace Larasharp.Tests.Unit;

/// <summary>A dictionary that implements only <see cref="IReadOnlyDictionary{TKey, TValue}"/>, never <see cref="IDictionary"/>.</summary>
internal sealed class ReadOnlyOnlyDictionary(Dictionary<string, int> inner) : IReadOnlyDictionary<string, int>
{
    public int this[string key] => inner[key];

    public IEnumerable<string> Keys => inner.Keys;

    public IEnumerable<int> Values => inner.Values;

    public int Count => inner.Count;

    public bool ContainsKey(string key) => inner.ContainsKey(key);

    public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => inner.GetEnumerator();

    public bool TryGetValue(string key, out int value) => inner.TryGetValue(key, out value);

    IEnumerator IEnumerable.GetEnumerator() => inner.GetEnumerator();
}
