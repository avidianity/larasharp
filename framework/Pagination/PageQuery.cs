using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using System.Buffers.Text;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.Metadata;

namespace Larasharp.Framework.Pagination;

/// <summary>
/// The <c>per_page</c> and <c>cursor</c> query parameters of a list endpoint.
/// Invalid values fail with 422 before the handler runs.
/// </summary>
[Microsoft.AspNetCore.Mvc.ModelBinder(typeof(PageQueryBinder))]
public sealed class PageQuery : IEndpointParameterMetadataProvider
{
    public const int DefaultPerPage = 50;
    public const int MaxPerPage = 100;
    public const int MaxCursorLength = 512;
    public const string PerPageField = "per_page";
    public const string CursorField = "cursor";
    public const string PerPageKey = "http-validation.PerPage";
    public const string CursorKey = "http-validation.Cursor";

    private const string After = "after";
    private const string Before = "before";

    private PageQuery(int perPage, string? direction, JsonNode? key)
    {
        PerPage = perPage;
        IsBackward = direction == Before;
        Key = key;
    }

    /// <summary>The page size, between 1 and <see cref="MaxPerPage"/>.</summary>
    public int PerPage { get; }

    /// <summary>True when the cursor asks for the page before its key.</summary>
    public bool IsBackward { get; }

    /// <summary>True when the request carried a cursor.</summary>
    public bool HasCursor => Key is not null;

    private JsonNode? Key { get; }

    public static ValueTask<PageQuery?> BindAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var messages = context.RequestServices.GetRequiredService<MessageCatalog>();
        var query = context.Request.Query;
        var perPage = ParsePerPage(query[PerPageField].ToString(), messages);
        var (direction, key) = ParseCursor(query[CursorField].ToString(), messages);
        return ValueTask.FromResult<PageQuery?>(new PageQuery(perPage, direction, key));
    }

    public static void PopulateMetadata(ParameterInfo parameter, EndpointBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Metadata.Add(new PaginationMetadata());
    }

    /// <summary>Encodes a cursor for the page after or before a key.</summary>
    public static string Encode<TKey>(TKey key, bool backward)
    {
        var payload = new JsonObject { [backward ? Before : After] = JsonSerializer.SerializeToNode(key) };
        return Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(payload));
    }

    /// <summary>Returns the cursor key as the type the list is ordered by, or fails with 422.</summary>
    public TKey? GetKey<TKey>(MessageCatalog messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        try
        {
            return Key is null ? default : Key.Deserialize<TKey>();
        }
        catch (JsonException)
        {
            throw Invalid(CursorField, messages.Get(CursorKey));
        }
    }

    private static int ParsePerPage(string value, MessageCatalog messages)
    {
        if (value.Length == 0)
        {
            return DefaultPerPage;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var perPage) && perPage is >= 1 and <= MaxPerPage
            ? perPage
            : throw Invalid(PerPageField, messages.Format(PerPageKey, ("Min", 1), ("Max", MaxPerPage)));
    }

    private static (string? Direction, JsonNode? Key) ParseCursor(string value, MessageCatalog messages)
    {
        if (value.Length == 0)
        {
            return (null, null);
        }

        var payload = value.Length <= MaxCursorLength ? Decode(value) : null;
        if (payload is not { Count: 1 } || payload.First() is not { Key: After or Before, Value: { } key } entry)
        {
            throw Invalid(CursorField, messages.Get(CursorKey));
        }

        return (entry.Key, key);
    }

    private static JsonObject? Decode(string value)
    {
        Span<byte> bytes = stackalloc byte[MaxCursorLength];
        if (!Base64Url.IsValid(value) || Base64Url.DecodeFromChars(value, bytes) is not (var written and > 0))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(bytes[..written]) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static HttpException Invalid(string field, string message) =>
        HttpException.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });
}
