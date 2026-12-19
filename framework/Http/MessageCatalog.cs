using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;

namespace Larasharp.Framework.Http;

/// <summary>
/// User-facing messages loaded from the JSON files in <c>lang/en</c>.
/// A key is the file name and the entry name, such as <c>http.not_found</c>.
/// </summary>
internal sealed class MessageCatalog
{
    private readonly FrozenDictionary<string, string> entries;

    private MessageCatalog(FrozenDictionary<string, string> entries) => this.entries = entries;

    /// <summary>Every loaded key.</summary>
    public IEnumerable<string> Keys => entries.Keys;

    /// <summary>Loads every JSON message file in the English language folder.</summary>
    public static MessageCatalog Load(string root)
    {
        var folder = Path.Combine(root, "lang", "en");
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            var prefix = Path.GetFileNameWithoutExtension(file) + ".";
            var values = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file))
                ?? throw new InvalidDataException($"The message file {file} is empty.");
            foreach (var (key, value) in values)
            {
                entries.Add(prefix + key, value);
            }
        }

        return new MessageCatalog(entries.ToFrozenDictionary(StringComparer.Ordinal));
    }

    /// <summary>Returns the message for a key and fails when the key is missing.</summary>
    public string Get(string key) =>
        entries.TryGetValue(key, out var message)
            ? message
            : throw new KeyNotFoundException($"The message key '{key}' is missing from lang/en.");

    /// <summary>Returns the message for a key with each <c>{name}</c> placeholder replaced.</summary>
    public string Format(string key, params ReadOnlySpan<(string Name, object Value)> values)
    {
        var message = Get(key);
        foreach (var (name, value) in values)
        {
            message = message.Replace(
                "{" + name + "}",
                Convert.ToString(value, CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
        }

        return message;
    }

    /// <summary>Fails when any of the keys is missing, so a missing message stops startup.</summary>
    public void Require(IEnumerable<string> keys)
    {
        var missing = keys.Where(key => !entries.ContainsKey(key)).ToList();
        if (missing.Count > 0)
        {
            throw new KeyNotFoundException("Message keys are missing from lang/en: " + string.Join(", ", missing));
        }
    }
}
