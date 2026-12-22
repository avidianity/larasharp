using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Larasharp.Framework.Http.ContentNegotiation;

/// <summary>Media type constants and Laravel-style <c>Accept</c> header negotiation for JSON and TOON.</summary>
public static class MediaTypes
{
    public const string Json = "application/json";
    public const string JsonUtf8 = "application/json; charset=utf-8";
    public const string Toon = "text/toon";
    public const string ToonUtf8 = "text/toon; charset=utf-8";
    public const string ToonAlias = "application/toon";

    /// <summary>Returns <c>true</c> when <paramref name="contentType"/> represents TOON (<c>text/toon</c> or <c>application/toon</c>).</summary>
    public static bool IsToon(string? contentType) =>
        TryMediaType(contentType, out var mediaType) && IsToonMediaType(mediaType);

    /// <summary>Returns <c>true</c> when <paramref name="contentType"/> represents JSON (<c>application/json</c> or <c>*+json</c>).</summary>
    public static bool IsJson(string? contentType) =>
        TryMediaType(contentType, out var mediaType)
        && (mediaType.Equals(Json, StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase));

    /// <summary>Selects <see cref="ResponseFormat.Toon"/> only when TOON is explicitly preferred over JSON; otherwise <see cref="ResponseFormat.Json"/>.</summary>
    public static ResponseFormat Negotiate(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var entries = ParseAccept(request.Headers.Accept).ToList();
        var toon = MaxQuality(entries, static media => IsToonMediaType(media.MediaType));
        if (toon is not > 0)
        {
            return ResponseFormat.Json;
        }

        var json = MaxQuality(entries, static media => media.MediaType.Equals(Json, StringComparison.OrdinalIgnoreCase));
        return json is null || toon.Value > json.Value ? ResponseFormat.Toon : ResponseFormat.Json;
    }

    private static double? MaxQuality(List<MediaTypeHeaderValue> entries, Func<MediaTypeHeaderValue, bool> match)
    {
        double? best = null;
        foreach (var entry in entries)
        {
            if (match(entry))
            {
                best = Math.Max(best ?? -1.0, entry.Quality ?? 1.0);
            }
        }

        return best;
    }

    internal static void AppendVaryAccept(IHeaderDictionary headers)
    {
        var present = headers.Vary
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .SelectMany(static value => value!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Any(static token => token.Equals(HeaderNames.Accept, StringComparison.OrdinalIgnoreCase)
                || token.Equals("*", StringComparison.Ordinal));
        if (!present)
        {
            headers.Append(HeaderNames.Vary, HeaderNames.Accept);
        }
    }

    private static bool TryMediaType(string? contentType, out StringSegment mediaType)
    {
        if (!string.IsNullOrWhiteSpace(contentType) && MediaTypeHeaderValue.TryParse(contentType, out var parsed))
        {
            mediaType = parsed.MediaType;
            return true;
        }

        mediaType = default;
        return false;
    }

    private static bool IsToonMediaType(StringSegment mediaType) =>
        mediaType.Equals(Toon, StringComparison.OrdinalIgnoreCase)
        || mediaType.Equals(ToonAlias, StringComparison.OrdinalIgnoreCase);

    internal static IEnumerable<MediaTypeHeaderValue> ParseAccept(StringValues values)
    {
        if (MediaTypeHeaderValue.TryParseList(values, out var parsed) && parsed is { Count: > 0 })
        {
            return parsed;
        }

        return values
            .Where(static header => !string.IsNullOrWhiteSpace(header))
            .SelectMany(static header => header!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Select(static part => MediaTypeHeaderValue.TryParse(part, out var media) ? media : null)
            .Where(static media => media is not null)!;
    }
}
