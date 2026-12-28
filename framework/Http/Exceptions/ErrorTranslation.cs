using Larasharp.Framework.Authorization;
using Larasharp.Framework.Foundation.Contracts;
using System.Text.Json;
using System.Text.RegularExpressions;
using Toon.Format;

namespace Larasharp.Framework.Http.Exceptions;

/// <summary>Turns any exception that reaches the HTTP root into an <see cref="HttpException"/>.</summary>
public static partial class ErrorTranslation
{
    /// <summary>Names the message for an invalid field type.</summary>
    public const string InvalidTypeKey = "http-validation.InvalidType";
    internal const string UnknownFieldKey = "http-validation.UnknownField";
    /// <summary>Names the message for malformed JSON.</summary>
    public const string InvalidJsonKey = "http-validation.InvalidJson";
    internal const string InvalidToonKey = "http-validation.InvalidToon";

    /// <summary>Returns the HTTP error for an exception; anything unknown becomes a 500.</summary>
    public static HttpException Translate(
        Exception exception,
        MessageCatalog messages,
        IApplicationExceptionHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(messages);
        return TranslateMapped(handler is not null ? handler.Map(exception) : exception, messages);
    }

    private static HttpException TranslateMapped(Exception mapped, MessageCatalog messages) => mapped switch
    {
        HttpException http => http,
        IHttpException httpException => HttpException.FromHttpException(httpException),
        AuthorizationException { Response: var response } =>
            HttpException.Authorization(response.Status ?? StatusCodes.Status403Forbidden, response.Code, response.Message),
        UnauthorizedAccessException denied when Access.IsDenial(denied) => HttpException.Forbidden(),
        ToonFormatException => Field("body", messages.Get(InvalidToonKey)),
        BadHttpRequestException bad => TranslateBadRequest(bad, messages),
        _ => new HttpException(mapped.Message, mapped),
    };

    private static HttpException TranslateBadRequest(BadHttpRequestException bad, MessageCatalog messages) => bad.InnerException switch
    {
        JsonException json => Json(json, messages),
        ToonFormatException => Field("body", messages.Get(InvalidToonKey)),
        _ => HttpException.FromStatus(bad.StatusCode, bad),
    };

    /// <summary>Converts a JSON path such as <c>$.parts[0].sku</c> to a field key such as <c>parts.0.sku</c>.</summary>
    public static string FieldKey(string path) =>
        Indexer().Replace(path, ".$1").TrimStart('$').TrimStart('.');

    /// <summary>Translates a JSON failure into an HTTP client error.</summary>
    public static HttpException Json(JsonException json, MessageCatalog messages)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(messages);
        var field = FieldKey(json.Path ?? string.Empty);
        if (field.Length == 0 || IsReaderException(json))
            return Field("body", messages.Get(InvalidJsonKey));

        if (IsUnmappedProperty(json))
            return Field(field, messages.Format(UnknownFieldKey, ("PropertyName", field)));

        return IsInvalidType(json)
            ? Field(field, messages.Format(InvalidTypeKey, ("PropertyName", field)))
            : Field("body", messages.Get(InvalidJsonKey));
    }

    private static bool IsReaderException(JsonException json) =>
        string.Equals(json.GetType().Name, "JsonReaderException", StringComparison.Ordinal)
        || string.Equals(json.InnerException?.GetType().Name, "JsonReaderException", StringComparison.Ordinal);

    private static bool IsUnmappedProperty(JsonException json) =>
        json.TargetSite?.Name.Contains("Unmapped", StringComparison.Ordinal) == true
        || json.Message.Contains("could not be mapped", StringComparison.OrdinalIgnoreCase);

    private static bool IsInvalidType(JsonException json) =>
        json.InnerException is FormatException or OverflowException or InvalidCastException or ArgumentException
        || json.TargetSite?.Name.Contains("Convert", StringComparison.Ordinal) == true
        || json.Message.Contains("could not be converted", StringComparison.OrdinalIgnoreCase);

    private static HttpException Field(string key, string message) =>
        HttpException.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal) { [key] = [message] });

    [GeneratedRegex(@"\[(\d+)\]")]
    private static partial Regex Indexer();
}
