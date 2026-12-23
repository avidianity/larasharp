using Larasharp.Framework.Support;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Configuration.Contracts;

/// <summary>Typed configuration repository exposing built-in options, custom environment values, and runtime overrides.</summary>
[SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "Matches typed configuration repository getter names.")]
[SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Matches typed configuration repository getter names.")]
public interface IConfigRepository
{
    bool Has(string key);
    object? Get(string key, object? defaultValue = null);
    string String(string key, string? defaultValue = null);
    int Integer(string key, int? defaultValue = null);
    double Float(string key, double? defaultValue = null);
    bool Boolean(string key, bool? defaultValue = null);
    IReadOnlyList<string> Array(string key, IReadOnlyList<string>? defaultValue = null);
    TEnum Enum<TEnum>(string key, TEnum? defaultValue = null) where TEnum : struct, Enum;
    Secret Secret(string key);
    void Set(string key, object? value);
    void Set(IEnumerable<KeyValuePair<string, object?>> values);
    void SetSection(string prefix, ConfigMap values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ArgumentNullException.ThrowIfNull(values);
        values.Flatten(prefix, Set);
    }

    IReadOnlyDictionary<string, object?> Section(string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        var needle = prefix + ".";
        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in All())
        {
            if (key.StartsWith(needle, StringComparison.OrdinalIgnoreCase))
                result[key[needle.Length..]] = value;
        }
        return result;
    }

    IReadOnlyDictionary<string, object?> All();
    IReadOnlyDictionary<string, string> Masked();
}
