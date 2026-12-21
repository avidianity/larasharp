using Larasharp.Framework.Authorization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Toon.Format;

namespace Larasharp.Framework.Http.Exceptions;

/// <summary>Turns any exception that reaches the HTTP root into an <see cref="HttpException"/>.</summary>
internal static partial class ErrorTranslation
{
    public const string InvalidTypeKey = "http-validation.InvalidType";
    public const string UnknownFieldKey = "http-validation.UnknownField";
    public const string InvalidJsonKey = "http-validation.InvalidJson";
    public const string InvalidToonKey = "http-validation.InvalidToon";

    /// <summary>Returns the HTTP error for an exception; anything unknown becomes a 500.</summary>
    public static HttpException Translate(Exception exception, MessageCatalog messages) => exception switch
    {
        HttpException http => http,
        AuthorizationException { Response: var response } =>
            HttpException.Authorization(response.Status ?? StatusCodes.Status403Forbidden, response.Code, response.Message),
        UnauthorizedAccessException denied when Access.IsDenial(denied) => HttpException.Forbidden(),
        ToonFormatException => Field("body", messages.Get(InvalidToonKey)),
        BadHttpRequestException { InnerException: JsonException json } => Json(json, messages),
        BadHttpRequestException { InnerException: ToonFormatException } => Field("body", messages.Get(InvalidToonKey)),
        BadHttpRequestException bad => HttpException.FromStatus(bad.StatusCode, bad),
        _ => new HttpException(exception.Message, exception),
    };

    /// <summary>Converts a JSON path such as <c>$.parts[0].sku</c> to a field key such as <c>parts.0.sku</c>.</summary>
    public static string FieldKey(string path) =>
        Indexer().Replace(path, ".$1").TrimStart('$').TrimStart('.');

    internal static HttpException Json(JsonException json, MessageCatalog messages)
    {
        var field = FieldKey(json.Path ?? string.Empty);
        if (field.Length > 0 && UnknownProperty().IsMatch(json.Message))
        {
            return Field(field, messages.Format(UnknownFieldKey, ("PropertyName", field)));
        }

        return field.Length > 0 && WrongType().IsMatch(json.Message)
            ? Field(field, messages.Format(InvalidTypeKey, ("PropertyName", field)))
            : Field("body", messages.Get(InvalidJsonKey));
    }

    private static HttpException Field(string key, string message) =>
        HttpException.Validation(new Dictionary<string, string[]>(StringComparer.Ordinal) { [key] = [message] });

    [GeneratedRegex(@"\[(\d+)\]")]
    private static partial Regex Indexer();

    [GeneratedRegex("^The JSON property '[^']+' could not be mapped")]
    private static partial Regex UnknownProperty();

    [GeneratedRegex("^The JSON value could not be converted")]
    private static partial Regex WrongType();
}
