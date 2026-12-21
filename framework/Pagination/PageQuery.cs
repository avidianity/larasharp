using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Microsoft.Extensions.Primitives;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Larasharp.Framework.Pagination;

/// <summary>
/// The <c>per_page</c> and <c>cursor</c> query parameters of a list endpoint.
/// Invalid values fail with 422 before the handler runs.
/// </summary>
[Microsoft.AspNetCore.Mvc.ModelBinder(typeof(PageQueryBinder))]
public sealed class PageQuery
{
    public const int DefaultPerPage = 50;
    public const int MaxPerPage = 100;
    public const int MaxCursorLength = 512;
    public const string PerPageField = "per_page";
    public const string CursorField = "cursor";
    public const string PerPageKey = "http-validation.PerPage";
    public const string CursorKey = "http-validation.Cursor";

    private PageQuery(int perPage, string? direction, JsonElement? key)
    {
        PerPage = perPage;
        IsBackward = direction == CursorCodec.Before;
        Key = key;
    }

    /// <summary>The page size, between 1 and <see cref="MaxPerPage"/>.</summary>
    public int PerPage { get; }

    /// <summary>True when the cursor asks for the page before its key.</summary>
    public bool IsBackward { get; }

    /// <summary>True when the request carried a cursor.</summary>
    public bool HasCursor => Key is not null;

    private JsonElement? Key { get; }

    /// <summary>Creates a <see cref="PageQuery"/> programmatically without an HTTP request.</summary>
    public static PageQuery Create(int perPage = DefaultPerPage, string? cursor = null)
    {
        ValidatePerPage(perPage);
        if (cursor is null)
            return new PageQuery(perPage, null, null);
        if (CursorCodec.Decode(cursor) is not { } decoded)
            throw new ArgumentException("Cursor is invalid.", nameof(cursor));
        return new PageQuery(perPage, decoded.Direction, decoded.Key);
    }

    internal static PageQuery Parse(HttpContext context) =>
        ParseQuery(context, static (query, messages, errors, perPage) =>
        {
            var (direction, key) = ParseCursor(query[CursorField], messages, errors);
            return new PageQuery(perPage, direction, key);
        });

    internal static void ValidatePerPage(int perPage)
    {
        if (perPage is < 1 or > MaxPerPage)
            throw new ArgumentOutOfRangeException(nameof(perPage), perPage, $"Page size must be between 1 and {MaxPerPage}.");
    }

    internal static TResult ParseQuery<TResult>(
        HttpContext context,
        Func<IQueryCollection, MessageCatalog, Dictionary<string, string[]>, int, TResult> build)
    {
        ArgumentNullException.ThrowIfNull(context);
        var messages = context.RequestServices.GetRequiredService<MessageCatalog>();
        var query = context.Request.Query;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var perPage = ParsePerPage(query[PerPageField], messages, errors);
        var result = build(query, messages, errors, perPage);
        return errors.Count > 0 ? throw HttpException.Validation(errors) : result;
    }

    /// <summary>Encodes a cursor for the page after or before a key.</summary>
    public static string Encode<TKey>(TKey key, bool backward) =>
        CursorCodec.Encode(key, backward);

    /// <summary>Encodes a cursor using source-generated JSON metadata for AOT compatibility.</summary>
    public static string Encode<TKey>(TKey key, bool backward, JsonTypeInfo<TKey> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return CursorCodec.Encode(key, backward, typeInfo);
    }

    /// <summary>Returns the cursor key as the type the list is ordered by, or fails with 422.</summary>
    public TKey? GetKey<TKey>(MessageCatalog messages) =>
        ReadKey<TKey>(messages, typeInfo: null);

    /// <summary>Returns the cursor key using source-generated JSON metadata for AOT compatibility, or fails with 422.</summary>
    public TKey? GetKey<TKey>(MessageCatalog messages, JsonTypeInfo<TKey> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return ReadKey(messages, typeInfo);
    }

    private TKey? ReadKey<TKey>(MessageCatalog messages, JsonTypeInfo<TKey>? typeInfo)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (Key is not { } element)
            return default;
        try
        {
            return CursorCodec.Deserialize(element, typeInfo);
        }
        catch (JsonException)
        {
            throw Invalid(CursorField, messages.Get(CursorKey));
        }
    }

    internal static int ParsePerPage(StringValues values, MessageCatalog messages, Dictionary<string, string[]> errors)
    {
        if (TryParseRange(values, DefaultPerPage, MaxPerPage, out var perPage))
            return perPage;
        errors[PerPageField] = [messages.Format(PerPageKey, ("Min", 1), ("Max", MaxPerPage))];
        return DefaultPerPage;
    }

    internal static bool TryParseRange(StringValues values, int defaultValue, int maxValue, out int parsed)
    {
        if (values.Count == 0)
        {
            parsed = defaultValue;
            return true;
        }
        if (values.Count == 1)
        {
            var raw = values[0] ?? "";
            if (raw.Length == 0)
            {
                parsed = defaultValue;
                return true;
            }
            if (int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 1 && value <= maxValue)
            {
                parsed = value;
                return true;
            }
        }
        parsed = defaultValue;
        return false;
    }

    private static (string? Direction, JsonElement? Key) ParseCursor(StringValues values, MessageCatalog messages, Dictionary<string, string[]> errors)
    {
        if (values.Count == 0)
            return (null, null);
        if (values.Count == 1)
        {
            var raw = values[0] ?? "";
            if (raw.Length == 0)
                return (null, null);
            if (CursorCodec.Decode(raw) is { } decoded)
                return (decoded.Direction, decoded.Key);
        }
        errors[CursorField] = [messages.Get(CursorKey)];
        return (null, null);
    }

    private static HttpException Invalid(string field, string message) =>
        HttpException.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });
}
