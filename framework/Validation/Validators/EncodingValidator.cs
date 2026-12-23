using FluentValidation;
using FluentValidation.Validators;
using System.Text;

namespace Larasharp.Framework.Validation.Validators;

/// <summary>Validates that a string or uploaded file conforms strictly to a specified character encoding.</summary>
internal sealed class EncodingValidator<T, TProperty> : AsyncPropertyValidator<T, TProperty>
{
    private const int ChunkSize = 16 * 1024;
    private readonly string encodingName;
    private readonly Encoding strictEncoding;
    private readonly bool skipEmpty;

    public EncodingValidator(string encodingName, bool skipEmpty)
    {
        this.encodingName = encodingName;
        strictEncoding = ResolveStrictEncoding(encodingName);
        this.skipEmpty = skipEmpty;
    }

    private static readonly Dictionary<string, Func<Encoding>> KnownEncodings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["utf-8"] = static () => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
        ["utf8"] = static () => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
        ["utf-16"] = static () => new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true),
        ["utf16"] = static () => new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true),
        ["utf-16le"] = static () => new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true),
        ["utf-16be"] = static () => new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true),
        ["utf-32"] = static () => new UTF32Encoding(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true),
        ["utf32"] = static () => new UTF32Encoding(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true),
        ["utf-32le"] = static () => new UTF32Encoding(bigEndian: false, byteOrderMark: false, throwOnInvalidCharacters: true),
        ["utf-32be"] = static () => new UTF32Encoding(bigEndian: true, byteOrderMark: false, throwOnInvalidCharacters: true),
        ["ascii"] = static () => Encoding.GetEncoding("us-ascii", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
        ["us-ascii"] = static () => Encoding.GetEncoding("us-ascii", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
        ["latin1"] = static () => Encoding.GetEncoding("iso-8859-1", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
        ["iso-8859-1"] = static () => Encoding.GetEncoding("iso-8859-1", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
    };

    public override string Name => "EncodingValidator";

    public static Encoding ResolveStrictEncoding(string encodingName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(encodingName);
        var trimmed = encodingName.Trim();
        return KnownEncodings.TryGetValue(trimmed, out var factory)
            ? factory()
            : Encoding.GetEncoding(trimmed, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public override async Task<bool> IsValidAsync(ValidationContext<T> context, TProperty value, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (value is null || (skipEmpty && value is string { Length: 0 }))
        {
            return true;
        }

        if (ValidationSetup.HasFieldFailed(context, context.PropertyPath))
        {
            return true;
        }

        context.MessageFormatter.AppendArgument("Encoding", encodingName);
        return value switch
        {
            IFormFile file => await IsValidFileAsync(file, cancellation).ConfigureAwait(false),
            string text => IsValidString(text),
            _ => false,
        };
    }

    protected override string GetDefaultMessageTemplate(string errorCode) => Localized(errorCode, Name);

    private async Task<bool> IsValidFileAsync(IFormFile file, CancellationToken cancellation)
    {
        var byteBuffer = new byte[ChunkSize];
        var decoder = strictEncoding.GetDecoder();
        var charBuffer = new char[strictEncoding.GetMaxCharCount(ChunkSize) + 4];
        try
        {
            var stream = file.OpenReadStream();
            await using (stream.ConfigureAwait(false))
            {
                while (true)
                {
                    var bytesRead = await stream.ReadAsync(byteBuffer.AsMemory(0, ChunkSize), cancellation).ConfigureAwait(false);
                    if (bytesRead == 0)
                    {
                        _ = decoder.GetChars(byteBuffer, 0, 0, charBuffer, 0, flush: true);
                        return true;
                    }

                    _ = decoder.GetChars(byteBuffer, 0, bytesRead, charBuffer, 0, flush: false);
                }
            }
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private bool IsValidString(string text)
    {
        try
        {
            _ = strictEncoding.GetBytes(text);
            return true;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }
}
