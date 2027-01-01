using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Http;

/// <summary>
/// User-facing messages loaded from built-in defaults and overridden by JSON files in <c>lang/en</c>.
/// A key is the file name and the entry name, such as <c>http.not_found</c>.
/// </summary>
public sealed class MessageCatalog
{
    private const string ResourcePrefix = "Larasharp.Framework.Http.Lang.";
    private const string ResourceSuffix = ".json";
    private readonly FrozenDictionary<string, string> entries;

    private MessageCatalog(FrozenDictionary<string, string> entries) => this.entries = entries;

    /// <summary>Every loaded key.</summary>
    public IEnumerable<string> Keys => entries.Keys;

    /// <summary>Loads built-in English defaults and overlays every JSON message file in <c>lang/en</c> if present.</summary>
    public static MessageCatalog Load(string root)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        LoadEmbedded(entries);
        var folder = Path.Combine(root, "lang", "en");
        if (Directory.Exists(folder))
            LoadDirectory(folder, entries);
        return new MessageCatalog(entries.ToFrozenDictionary(StringComparer.Ordinal));
    }

    private static void LoadEmbedded(Dictionary<string, string> entries)
    {
        var assembly = typeof(MessageCatalog).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().OrderBy(n => n, StringComparer.Ordinal))
        {
            if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal) || !name.EndsWith(ResourceSuffix, StringComparison.Ordinal))
                continue;
            var stem = name[ResourcePrefix.Length..^ResourceSuffix.Length];
            using var stream = assembly.GetManifestResourceStream(name)!;
            Merge(stream, name, stem + ".", entries);
        }
    }

    private static void LoadDirectory(string folder, Dictionary<string, string> entries)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            AssetReadObserver.Notify(file);
            using var stream = File.OpenRead(file);
            Merge(stream, file, Path.GetFileNameWithoutExtension(file) + ".", entries);
        }
    }

    private static void Merge(Stream stream, string source, string prefix, Dictionary<string, string> entries)
    {
        using var document = JsonDocument.Parse(stream);
        if (document.RootElement.ValueKind == JsonValueKind.Null)
            throw new InvalidDataException($"The message file {source} is empty.");
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException($"The message file {source} must contain a JSON object.");
        foreach (var property in document.RootElement.EnumerateObject())
        {
            entries[prefix + property.Name] = property.Value.ValueKind == JsonValueKind.Null
                ? null!
                : property.Value.GetString()
                    ?? throw new JsonException($"Message '{property.Name}' in {source} must be a string.");
        }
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
