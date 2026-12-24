using System.Text.Json;

namespace Larasharp.Framework.OAuth.Clients;

/// <summary>Reads the client metadata fields that metadata documents and dynamic registration share.</summary>
internal static class ClientMetadata
{
    private const int MaxRedirectUris = 20;
    private const int MaxNameLength = 200;

    /// <summary>Checks for a JSON object with readable names. Looking up a name in any other object can throw.</summary>
    internal static bool IsObject(JsonElement document) =>
        document.ValueKind == JsonValueKind.Object
        && document.EnumerateObject().All(property => Read(() => property.Name) is not null);

    /// <summary>Returns a string field, or null when it is absent, another type, or text that cannot be stored.</summary>
    internal static string? Text(JsonElement document, string name) =>
        document.TryGetProperty(name, out var value) ? Text(value) : null;

    /// <summary>Returns the strings of an array, the fallback when it is absent, or null when it is malformed.</summary>
    internal static string[]? Strings(JsonElement document, string name, string[]? fallback)
    {
        if (!document.TryGetProperty(name, out var value))
            return fallback;
        if (value.ValueKind != JsonValueKind.Array)
            return null;
        var items = value.EnumerateArray().Select(Text).OfType<string>().ToArray();
        return items.Length == value.GetArrayLength() ? items : null;
    }

    /// <summary>Returns the display name without control or formatting characters that could disguise it.</summary>
    internal static string? Name(JsonElement document)
    {
        var name = Text(document, "client_name")?.Trim();
        return name is { Length: > 0 and <= MaxNameLength } && !name.EnumerateRunes().Any(IsDeceptive) ? name : null;
    }

    internal static string[]? RedirectUris(JsonElement document) =>
        Strings(document, "redirect_uris", fallback: null) is { Length: > 0 and <= MaxRedirectUris } uris
        && uris.All(uri => RedirectUri.IsAllowed(uri, allowPrivateScheme: false))
            ? uris
            : null;

    private static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? Read(value.GetString) : null;

    private static string? Read(Func<string?> read)
    {
        try
        {
            return read() is { } text && PlainText.IsStorable(text) ? text : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static bool IsDeceptive(System.Text.Rune rune) =>
        System.Text.Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control
            or System.Globalization.UnicodeCategory.Format
            or System.Globalization.UnicodeCategory.LineSeparator
            or System.Globalization.UnicodeCategory.ParagraphSeparator;
}
