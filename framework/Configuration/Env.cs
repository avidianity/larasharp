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
    private readonly ConcurrentDictionary<string, string> display = new(StringComparer.Ordinal);

    private readonly bool prefersProcess;

    /// <param name="raw">The values, which already contain the process environment when the application loaded them.</param>
    /// <param name="prefersProcess">Whether a variable of the process wins over <paramref name="raw"/>.</param>
    internal Env(IReadOnlyDictionary<string, string> raw, bool prefersProcess = false)
    {
        this.raw = raw;
        this.prefersProcess = prefersProcess;
    }

    /// <summary>The keys that were read and have a value, with masked secrets.</summary>
    internal IReadOnlyDictionary<string, string> Display => display;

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

    public bool Bool(string key, bool defaultValue)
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

    public Uri Uri(string key, Uri defaultValue) => OptionalUri(key) ?? defaultValue;

    public Uri? OptionalUri(string key, Uri? defaultValue = null)
    {
        var text = OptionalString(key);
        if (text is null)
            return defaultValue;
        return System.Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri : throw SettingsError.Of(key, "must be an absolute URL.");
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

    private string? Find(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var processValue = prefersProcess ? Environment.GetEnvironmentVariable(key) : null;
        if (!string.IsNullOrWhiteSpace(processValue))
            return processValue.Trim();
        return raw.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
    }

    /// <summary>Keeps a value hidden when any reader treated it as a secret.</summary>
    private void Remember(string key, string value) =>
        display.AddOrUpdate(key, ConfigMasking.HasUserInfo(value) ? ConfigMasking.Hidden : value,
            (_, known) => known == ConfigMasking.Hidden || ConfigMasking.HasUserInfo(value) ? ConfigMasking.Hidden : value);
}
