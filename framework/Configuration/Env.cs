using Larasharp.Framework.Support;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Larasharp.Framework.Configuration;

/// <summary>Typed environment variable reader with process-over-dotenv precedence.</summary>
[SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Matches typed environment reader getter names.")]
[SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches typed environment reader getter names.")]
public sealed class Env
{
    private readonly IReadOnlyDictionary<string, string> raw;

    internal Env(IReadOnlyDictionary<string, string> raw) => this.raw = raw;

    public string String(string key, string defaultValue) => OptionalString(key) ?? defaultValue;

    public string? OptionalString(string key, string? defaultValue = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var processValue = Environment.GetEnvironmentVariable(key);
        if (!string.IsNullOrWhiteSpace(processValue))
            return processValue.Trim();
        return raw.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : defaultValue;
    }

    public int Int(string key, int defaultValue) => OptionalInt(key) ?? defaultValue;

    public int? OptionalInt(string key)
    {
        var text = OptionalString(key);
        if (text is null)
            return null;
        return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw new InvalidDataException(key);
    }

    public bool Bool(string key, bool defaultValue)
    {
        var text = OptionalString(key);
        if (text is null)
            return defaultValue;
        return bool.TryParse(text, out var parsed) ? parsed : throw new InvalidDataException(key);
    }

    public Secret Secret(string key, string defaultValue = "") => new(OptionalString(key) ?? defaultValue);

    public Secret Secret(string key, Secret defaultValue) => OptionalSecret(key) ?? defaultValue;

    public Secret? OptionalSecret(string key, Secret? defaultValue = null) => OptionalString(key) is { } value ? new Secret(value) : defaultValue;

    public Uri Uri(string key, Uri defaultValue) => OptionalUri(key) ?? defaultValue;

    public Uri? OptionalUri(string key, Uri? defaultValue = null)
    {
        var text = OptionalString(key);
        if (text is null)
            return defaultValue;
        return System.Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri : throw new InvalidDataException(key);
    }

    public IReadOnlyList<string> List(string key, IReadOnlyList<string>? defaultValue = null)
    {
        var text = OptionalString(key);
        return text is null
            ? defaultValue ?? []
            : text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    public TEnum Enum<TEnum>(string key, TEnum defaultValue) where TEnum : struct, Enum
    {
        var text = OptionalString(key);
        if (text is null)
            return defaultValue;
        return System.Enum.TryParse<TEnum>(text, ignoreCase: true, out var parsed)
            && text.Equals(System.Enum.GetName(parsed), StringComparison.OrdinalIgnoreCase)
            ? parsed
            : throw new InvalidDataException(key);
    }
}
