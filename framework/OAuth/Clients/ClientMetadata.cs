using System.Text.Json;

namespace Larasharp.Framework.OAuth.Clients;

/// <summary>Reads the client metadata fields that metadata documents and dynamic registration share.</summary>
internal static class ClientMetadata
{
    private const int MaxRedirectUris = 20;
    private const int MaxNameLength = 200;

    internal static string? Text(JsonElement document, string name) =>
        document.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Returns the strings of an array, the fallback when it is absent, or null when it is malformed.</summary>
    internal static string[]? Strings(JsonElement document, string name, string[]? fallback)
    {
        if (!document.TryGetProperty(name, out var value))
            return fallback;
        if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
            return null;
        return [.. value.EnumerateArray().Select(item => item.GetString()!)];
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

    private static bool IsDeceptive(System.Text.Rune rune) =>
        System.Text.Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control
            or System.Globalization.UnicodeCategory.Format
            or System.Globalization.UnicodeCategory.LineSeparator
            or System.Globalization.UnicodeCategory.ParagraphSeparator;
}
