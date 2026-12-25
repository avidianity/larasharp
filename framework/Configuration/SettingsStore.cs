using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Configuration;

/// <summary>Holds the settings of every package. A section is read from the environment when it is first used.</summary>
public sealed class SettingsStore
{
    private readonly Lock gate = new();
    private readonly IReadOnlyDictionary<string, string> raw;
    private readonly Dictionary<string, Entry> sections = new(StringComparer.OrdinalIgnoreCase);
    private bool frozen;

    /// <summary>Creates a store that reads only these variables. A package uses it to test its settings without a host.</summary>
    public SettingsStore(IReadOnlyDictionary<string, string> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        raw = variables;
    }

    /// <summary>Gets the settings of one package.</summary>
    public T Get<T>()
        where T : class, ISettings<T>
    {
        lock (gate)
            return (T)Find<T>().Value;
    }

    /// <summary>Replaces the settings of one package. Call it in a configuration file, before the providers register.</summary>
    public void Change<T>(Func<T, Env, T> change)
        where T : class, ISettings<T>
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (gate)
        {
            if (frozen)
                throw new InvalidOperationException($"The settings section '{T.Section}' cannot change after the service providers started to register. Change it in WithConfig.");
            var entry = Find<T>();
            sections[T.Section] = entry with { Value = change((T)entry.Value, entry.Env) };
        }
    }

    /// <summary>Refuses later changes, because a provider may already have used the old value.</summary>
    internal void Freeze()
    {
        lock (gate)
            frozen = true;
    }

    /// <summary>Copies the values, so that a change to the copy does not reach this store.</summary>
    internal SettingsStore Copy()
    {
        var copy = new SettingsStore(raw);
        lock (gate)
        {
            foreach (var (name, entry) in sections)
                copy.sections[name] = entry;
        }
        return copy;
    }

    /// <summary>Lists the keys that a section read, with masked secrets, or <see langword="null"/> when no package has this section.</summary>
    internal IReadOnlyDictionary<string, string>? Display(string section)
    {
        lock (gate)
            return sections.TryGetValue(section, out var entry) ? entry.Env.Display : null;
    }

    internal IReadOnlyDictionary<string, string>[] DisplayAll()
    {
        lock (gate)
            return [.. sections.Values.Select(static entry => entry.Env.Display)];
    }

    private Entry Find<T>()
        where T : class, ISettings<T>
    {
        if (sections.TryGetValue(T.Section, out var found))
        {
            return found.Value is T
                ? found
                : throw new InvalidOperationException($"The settings section '{T.Section}' belongs to {found.Value.GetType().FullName}, so {typeof(T).FullName} needs another name.");
        }
        var env = new Env(raw);
        var entry = new Entry(T.Read(env), env);
        sections[T.Section] = entry;
        return entry;
    }

    private sealed record Entry(object Value, Env Env);
}
