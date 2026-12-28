using Larasharp.Framework.Configuration.Contracts;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Configuration;

/// <summary>Holds the settings of every package. A section is read from the environment when it is first used.</summary>
public sealed partial class SettingsStore
{
    private readonly Lock gate = new();
    private readonly IReadOnlyDictionary<string, string> raw;
    private readonly ConcurrentDictionary<string, byte> secretKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Entry> sections = new(StringComparer.OrdinalIgnoreCase);
    private bool frozen;
    private IReadOnlyDictionary<string, string>? selectedKeys;

    private string[]? selectedSections;
    internal bool IsDisplay => selectedSections is not null;

    /// <summary>Creates a diagnostic copy restricted to a key prefix and the named sections and their children.</summary>
    public SettingsStore ForDisplay(string? keyPrefix, params string[] sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        return Copy([.. sections], keyPrefix);
    }

    private void SelectKeys(string filter)
    {
        var separator = filter.IndexOf('_', StringComparison.Ordinal);
        if (separator < 0 && filter.Any(char.IsLower))
            return;
        var prefix = separator < 0 ? filter : filter[..(separator + 1)];
        if (raw.Keys.Any(key => key.StartsWith(filter, StringComparison.OrdinalIgnoreCase)))
            selectedKeys = raw.Where(pair => pair.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToDictionary(StringComparer.Ordinal);
    }

    internal bool Includes(string section) => selectedKeys is not null || MatchesSection(section);

    private bool MatchesSection(string section) => selectedSections is not { Length: > 0 }
        || selectedSections.Any(name => section.Equals(name, StringComparison.OrdinalIgnoreCase)
            || section.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase));

    /// <summary>Creates a store that reads only these variables. A package uses it to test its settings without a host.</summary>
    public SettingsStore(IReadOnlyDictionary<string, string> variables, string? basePath = null)
    {
        ArgumentNullException.ThrowIfNull(variables);
        raw = variables;
        BasePath = basePath;
    }

    /// <summary>Gets the folder of the loaded environment file, or null when loaded from memory.</summary>
    public string? BasePath { get; }

    /// <summary>Creates an environment reader over the raw variables of this store.</summary>
    public Env CreateEnv() => new(raw, secretKeys);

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
            if (!Includes(T.Section))
                return;
            var entry = Find<T>();
            var changed = change((T)entry.Value, entry.Env);
            sections[T.Section] = entry with
            {
                Value = changed is AppOptions app && entry.Value is AppOptions original
                    ? app with { Instance = original.Instance }
                    : changed,
            };
        }
    }

    /// <summary>Refuses later changes, because a provider may already have used the old value.</summary>
    internal void Freeze()
    {
        lock (gate)
            frozen = true;
    }

    /// <summary>Copies the values, so that a change to the copy does not reach this store.</summary>
    internal SettingsStore Copy() => Copy(selectedSections, null);

    private SettingsStore Copy(string[]? selection, string? keyPrefix)
    {
        var copy = new SettingsStore(raw, BasePath)
        {
            FileName = FileName,
            LocalDefaults = LocalDefaults,
            selectedSections = selection,
            selectedKeys = selectedKeys,
        };
        if (!string.IsNullOrWhiteSpace(keyPrefix))
            copy.SelectKeys(keyPrefix);
        lock (gate)
        {
            foreach (var key in secretKeys.Keys)
                copy.secretKeys[key] = 0;
            foreach (var pair in Custom)
                copy.Custom.Add(pair);
            foreach (var (name, entry) in sections)
            {
                if (copy.MatchesSection(name))
                    copy.sections[name] = entry with { Env = entry.Env.Copy(copy.secretKeys) };
            }
        }
        return copy;
    }

    /// <summary>Lists the keys that a section and its subsections read, with masked secrets, or <see langword="null"/> when no package has this section.</summary>
    public IReadOnlyDictionary<string, string>? SectionDisplay(string section)
    {
        lock (gate)
        {
            var prefix = section + ".";
            Dictionary<string, string>? combined = null;
            foreach (var (name, entry) in sections)
            {
                if (!Includes(name) || (!name.Equals(section, StringComparison.OrdinalIgnoreCase)
                    && !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                combined ??= new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (key, value) in entry.Env.Display)
                {
                    if (combined.GetValueOrDefault(key) != ConfigMasking.Hidden)
                        combined[key] = secretKeys.ContainsKey(key) ? ConfigMasking.Hidden : value;
                }
            }
            return combined;
        }
    }

    internal IDictionary<string, object?> Custom { get; } = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Supplies application values for dotted lookups in the configuration repository.</summary>
    public void Section(string name, ConfigMap values)
    {
        ArgumentNullException.ThrowIfNull(values);
        lock (gate)
        {
            if (frozen)
                throw new InvalidOperationException("Add configuration entries in WithConfig before provider registration.");
            values.Flatten(name, (key, value) =>
            {
                if (value is null)
                    Custom.Remove(key);
                else
                    Custom[key] = value;
            });
        }
    }

    /// <summary>Lists the variables read by settings, masking secrets across sections.</summary>
    public IReadOnlyDictionary<string, string> Display
    {
        get
        {
            var merged = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in DisplayAll().SelectMany(static read => read))
            {
                if (merged.GetValueOrDefault(key) != ConfigMasking.Hidden)
                    merged[key] = secretKeys.ContainsKey(key) ? ConfigMasking.Hidden : value;
            }
            return merged;
        }
    }

    internal IReadOnlyDictionary<string, string>[] DisplayAll()
    {
        lock (gate)
        {
            if (selectedSections is { Length: > 0 })
                return [.. sections.Where(pair => Includes(pair.Key)).Select(static pair => pair.Value.Env.Display)];
            var hidden = secretKeys.Keys.ToDictionary(static key => key, static _ => ConfigMasking.Hidden, StringComparer.Ordinal);
            return [.. sections.Values.Select(static entry => entry.Env.Display), hidden];
        }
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
        var env = new Env(selectedKeys is not null && !MatchesSection(T.Section) ? selectedKeys : raw, secretKeys);
        var entry = new Entry(T.Read(env), env);
        sections[T.Section] = entry;
        return entry;
    }

    private sealed record Entry(object Value, Env Env);
}
