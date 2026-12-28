using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Support;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Larasharp.Framework.Configuration;

/// <summary>Thread-safe configuration repository with strict typed getters and secret masking.</summary>
[SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Matches typed configuration repository getter names.")]
[SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches typed configuration repository getter names.")]
public sealed class ConfigRepository : IConfigRepository
{
    private readonly SettingsStore? source;
    private readonly DriverCatalog? catalog;
    private readonly ConcurrentDictionary<string, object?> entries = new(StringComparer.OrdinalIgnoreCase);

    public ConfigRepository()
    {
    }

    internal ConfigRepository(SettingsStore options, DriverCatalog catalog) : this(options) => this.catalog = catalog;

    public ConfigRepository(SettingsStore options)
    {
        ArgumentNullException.ThrowIfNull(options);
        source = options;
        foreach (var (key, value) in options.Raw)
        {
            if (!string.IsNullOrWhiteSpace(value))
                entries[key] = ConfigMasking.IsSensitiveKey(key) ? new Secret(value) : value;
        }
        Set(options.Custom);
    }

    public ConfigRepository(IEnumerable<KeyValuePair<string, object?>> initial)
    {
        ArgumentNullException.ThrowIfNull(initial);
        Set(initial);
    }

    public bool Has(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return entries.TryGetValue(key, out var value) && value is not null;
    }

    public object? Get(string key, object? defaultValue = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return entries.TryGetValue(key, out var value) && value is not null ? value : defaultValue;
    }

    public string String(string key, string? defaultValue = null)
    {
        if (!TryGetRaw(key, out var value))
            return defaultValue ?? throw Missing(key);
        return value switch
        {
            string text => text,
            Secret secret => secret.Reveal(),
            _ => throw InvalidType(key, "string", value),
        };
    }

    public int Integer(string key, int? defaultValue = null)
    {
        if (!TryGetRaw(key, out var value))
            return defaultValue ?? throw Missing(key);
        if (value is int number)
            return number;
        if (value is string text && int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        throw InvalidType(key, "integer", value);
    }

    public double Float(string key, double? defaultValue = null)
    {
        if (!TryGetRaw(key, out var value))
            return defaultValue ?? throw Missing(key);
        return value switch
        {
            double number when double.IsFinite(number) => number,
            float number when float.IsFinite(number) => number,
            decimal number => (double)number,
            int number => number,
            long number => number,
            string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed) => parsed,
            _ => throw InvalidType(key, "float", value),
        };
    }

    public bool Boolean(string key, bool? defaultValue = null)
    {
        if (!TryGetRaw(key, out var value))
            return defaultValue ?? throw Missing(key);
        if (value is bool flag)
            return flag;
        if (value is string text && bool.TryParse(text, out var parsed))
            return parsed;
        throw InvalidType(key, "boolean", value);
    }

    public IReadOnlyList<string> Array(string key, IReadOnlyList<string>? defaultValue = null)
    {
        if (!TryGetRaw(key, out var value))
            return defaultValue ?? throw Missing(key);
        return value switch
        {
            IReadOnlyList<string> list => list,
            IEnumerable<string> sequence => [.. sequence],
            string text => text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            _ => throw InvalidType(key, "array", value),
        };
    }

    public TEnum Enum<TEnum>(string key, TEnum? defaultValue = null) where TEnum : struct, Enum
    {
        if (!TryGetRaw(key, out var value))
            return defaultValue ?? throw Missing(key);
        if (value is TEnum typed)
            return typed;
        if (value is string text && System.Enum.TryParse<TEnum>(text, ignoreCase: true, out var parsed)
            && text.Equals(System.Enum.GetName(parsed), StringComparison.OrdinalIgnoreCase))
            return parsed;
        throw InvalidType(key, typeof(TEnum).Name, value);
    }

    public Secret Secret(string key)
    {
        if (!TryGetRaw(key, out var value))
            throw Missing(key);
        return value switch
        {
            Secret secret => secret,
            string text => new Secret(text),
            _ => throw InvalidType(key, "secret", value),
        };
    }

    public void Set(string key, object? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (value is null)
            entries.TryRemove(key, out _);
        else
            entries[key] = value;
    }

    public void Set(IEnumerable<KeyValuePair<string, object?>> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        foreach (var (key, value) in values)
            Set(key, value);
    }

    public void SetSection(string prefix, ConfigMap values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ArgumentNullException.ThrowIfNull(values);
        values.Flatten(prefix, Set);
    }

    public IReadOnlyDictionary<string, object?> Section(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        var needle = prefix + ".";
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in entries)
        {
            if (value is not null && key.StartsWith(needle, StringComparison.OrdinalIgnoreCase))
                result[key[needle.Length..]] = value;
        }
        return result;
    }

    public IReadOnlyDictionary<string, object?> All() =>
        new Dictionary<string, object?>(entries, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, string> Masked()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var display = source?.Display;
        foreach (var (key, value) in entries)
        {
            if (value is null)
                continue;
            var text = display?.GetValueOrDefault(key) == ConfigMasking.Hidden ? ConfigMasking.Hidden : FormatDisplay(key, value);
            result[key] = catalog?.MaskDisplay(key, text) ?? DriverCatalog.Undeclared(key, text);
        }
        return result;
    }

    private bool TryGetRaw(string key, out object value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (entries.TryGetValue(key, out var found) && found is not null)
        {
            value = found;
            return true;
        }
        value = null!;
        return false;
    }

    private static string FormatDisplay(string key, object value)
    {
        if (value is Secret)
            return ConfigMasking.Hidden;
        return ConfigMasking.Mask(key, value switch
        {
            bool flag => flag ? "true" : "false",
            IReadOnlyList<string> list => string.Join(',', list),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        });
    }

    private static InvalidOperationException Missing(string key) =>
        new($"Configuration value for key [{key}] is missing.");

    private static InvalidOperationException InvalidType(string key, string expected, object actual) =>
        new($"Configuration value for key [{key}] must be {expected}, got {actual.GetType().Name}.");
}
