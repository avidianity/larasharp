using Larasharp.Framework.Support;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Larasharp.Framework.Configuration;

/// <summary>
/// Typed reader of environment variables.
/// It remembers each key that it reads for <c>config:show</c>, and never the value of a secret.
/// </summary>
[SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Matches typed environment reader getter names.")]
[SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches typed environment reader getter names.")]
public sealed class Env
{
    private readonly IReadOnlyDictionary<string, string> raw;
    private readonly ConcurrentDictionary<string, byte>? secretKeys;
    private readonly ConcurrentDictionary<string, string> display = new(StringComparer.Ordinal);

    /// <param name="raw">The values, which already contain the process environment when the application loaded them.</param>
    internal Env(IReadOnlyDictionary<string, string> raw, ConcurrentDictionary<string, byte>? secretKeys = null)
    {
        this.raw = raw;
        this.secretKeys = secretKeys;
    }

    /// <summary>The keys that were read and have a value, with masked secrets.</summary>
    internal IReadOnlyDictionary<string, string> Display => display;

    internal Env Copy(ConcurrentDictionary<string, byte> secrets)
    {
        var copy = new Env(raw, secrets);
        foreach (var (key, value) in display)
            copy.Remember(key, value);
        return copy;
    }

    public string String(string key, string defaultValue) => OptionalString(key) ?? defaultValue;

    public string? OptionalString(string key, string? defaultValue = null)
    {
        var value = Find(key);
        if (value is null)
            return defaultValue;
        Remember(key, ConfigMasking.Mask(key, value));
        return value;
    }

    public int Int(string key, int defaultValue) => OptionalInt(key) ?? defaultValue;

    public int? OptionalInt(string key)
    {
        var text = OptionalString(key);
        if (text is null)
            return null;
        return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw SettingsError.Of(key, "must be a whole number.");
    }

    public bool Bool(string key, bool defaultValue) => OptionalBool(key) ?? defaultValue;

    public bool? OptionalBool(string key, bool? defaultValue = null)
    {
        var text = OptionalString(key);
        if (text is null)
            return defaultValue;
        return bool.TryParse(text, out var parsed) ? parsed : throw SettingsError.Of(key, "must be true or false.");
    }

    public Secret Secret(string key, string defaultValue = "") => OptionalSecret(key) ?? new Secret(defaultValue);

    public Secret Secret(string key, Secret defaultValue) => OptionalSecret(key) ?? defaultValue;

    public Secret? OptionalSecret(string key, Secret? defaultValue = null)
    {
        var value = Find(key);
        if (value is null)
            return defaultValue;
        Remember(key, ConfigMasking.Hidden);
        return new Secret(value);
    }

    /// <summary>Preserves surrounding spaces when they are part of a password.</summary>
    public Secret? ExactSecret(string key)
    {
        if (!raw.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
            return null;
        Remember(key, ConfigMasking.Hidden);
        return new Secret(value);
    }

    /// <summary>Reads comma-separated secrets without recording any part of the list for display.</summary>
    public IReadOnlyList<Secret> SecretList(string key, bool keepEmpty = false) =>
        OptionalSecret(key)?.Reveal().Split(',', StringSplitOptions.TrimEntries | (keepEmpty ? StringSplitOptions.None : StringSplitOptions.RemoveEmptyEntries))
            .Select(static value => new Secret(value)).ToArray() ?? [];

    public Uri Uri(string key, Uri defaultValue) => OptionalUri(key) ?? defaultValue;

    public Uri? OptionalUri(string key, Uri? defaultValue = null)
    {
        var text = OptionalString(key);
        if (text is null)
            return defaultValue;
        // Only some systems read a bare path as a file URL.
        return System.Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && (!uri.IsFile || text.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            ? uri : throw SettingsError.Of(key, "must be an absolute URL.");
    }

    /// <summary>Reads values that are separated by commas. An empty entry is left out, or kept so that a check can refuse it.</summary>
    public IReadOnlyList<string> List(string key, IReadOnlyList<string>? defaultValue = null, bool keepEmpty = false)
    {
        var text = OptionalString(key);
        return text is null
            ? defaultValue ?? []
            : text.Split(',', StringSplitOptions.TrimEntries | (keepEmpty ? StringSplitOptions.None : StringSplitOptions.RemoveEmptyEntries));
    }

    public TEnum Enum<TEnum>(string key, TEnum defaultValue) where TEnum : struct, Enum
    {
        var text = OptionalString(key);
        if (text is null)
            return defaultValue;
        return System.Enum.TryParse<TEnum>(text, ignoreCase: true, out var parsed)
            && text.Equals(System.Enum.GetName(parsed), StringComparison.OrdinalIgnoreCase)
            ? parsed
            : throw SettingsError.Of(key, $"must be one of: {string.Join(", ", System.Enum.GetNames<TEnum>())}.");
    }

    /// <summary>Lists the variable names that start with <paramref name="prefix"/> and end with <paramref name="suffix"/>.</summary>
    public IEnumerable<string> Keys(string prefix, string suffix = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ArgumentNullException.ThrowIfNull(suffix);
        return raw.Keys.Where(key =>
            key.Length > prefix.Length + suffix.Length
            && key.StartsWith(prefix, StringComparison.Ordinal)
            && key.EndsWith(suffix, StringComparison.Ordinal));
    }

    private string? Find(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return raw.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
    }

    /// <summary>Keeps a value hidden when any reader treated it as a secret.</summary>
    private void Remember(string key, string value)
    {
        if (value == ConfigMasking.Hidden)
            secretKeys?.TryAdd(key, 0);
        else if (secretKeys?.ContainsKey(key) == true)
            value = ConfigMasking.Hidden;
        display.AddOrUpdate(key, value, (_, known) => known == ConfigMasking.Hidden ? known : value);
    }
}
