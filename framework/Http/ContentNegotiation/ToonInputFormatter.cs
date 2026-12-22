using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Toon.Format;

namespace Larasharp.Framework.Http.ContentNegotiation;

/// <summary>Deserializes <c>text/toon</c> and <c>application/toon</c> request bodies into typed controller models.</summary>
internal sealed class ToonInputFormatter : TextInputFormatter
{
    private readonly JsonSerializerOptions jsonOptions;

    public ToonInputFormatter(JsonSerializerOptions jsonOptions)
    {
        ArgumentNullException.ThrowIfNull(jsonOptions);
        this.jsonOptions = jsonOptions;
        SupportedMediaTypes.Add(MediaTypeHeaderValue.Parse(MediaTypes.Toon));
        SupportedMediaTypes.Add(MediaTypeHeaderValue.Parse(MediaTypes.ToonAlias));
        SupportedEncodings.Add(UTF8EncodingWithoutBOM);
    }

    public override bool CanRead(InputFormatterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return base.CanRead(context) && SelectCharacterEncoding(context) is not null;
    }

    public override Task<InputFormatterResult> ReadAsync(InputFormatterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var encoding = SelectCharacterEncoding(context)
            ?? throw new BadHttpRequestException("Unsupported character encoding.", StatusCodes.Status415UnsupportedMediaType);
        return ReadRequestBodyAsync(context, encoding);
    }

    public override async Task<InputFormatterResult> ReadRequestBodyAsync(InputFormatterContext context, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(encoding);
        var text = await ReadTextAsync(context, encoding).ConfigureAwait(false);
        object? model;
        try
        {
            model = ToonCodec.Decode(text, context.ModelType, jsonOptions);
        }
        catch (JsonException json) when (HasFieldPath(json))
        {
            context.ModelState.TryAddModelError(string.Empty, json, context.Metadata);
            return await InputFormatterResult.FailureAsync().ConfigureAwait(false);
        }
        catch (JsonException json)
        {
            throw ToonFormatException.Validation(json.Message, null, null, json);
        }

        if (model is null && !context.TreatEmptyInputAsDefaultValue)
        {
            throw ToonFormatException.Validation("The request body cannot be null.");
        }

        return await InputFormatterResult.SuccessAsync(model).ConfigureAwait(false);
    }

    private static async Task<string> ReadTextAsync(InputFormatterContext context, Encoding encoding)
    {
        try
        {
            using var reader = new StreamReader(
                context.HttpContext.Request.Body,
                encoding,
                detectEncodingFromByteOrderMarks: false,
                leaveOpen: true);
            return await reader.ReadToEndAsync(context.HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (DecoderFallbackException error)
        {
            throw ToonFormatException.Syntax(error.Message, null, null, error);
        }
    }

    private static bool HasFieldPath(JsonException error) =>
        error.Path is { Length: > 0 } path && !path.Equals("$", StringComparison.Ordinal);
}
