using Larasharp.Framework.OAuth.Exceptions;
using Microsoft.Extensions.Primitives;

namespace Larasharp.Framework.OAuth;

/// <summary>Reads request parameters under the OAuth rules: an empty value counts as absent and no parameter can repeat.</summary>
internal sealed class OAuthParameters(IEnumerable<KeyValuePair<string, StringValues>> source)
{
    private const int MaxValueLength = 8192;

    private readonly Dictionary<string, StringValues> values = source.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

    internal static async Task<OAuthParameters> ReadFormAsync(HttpContext context)
    {
        if (!context.Request.HasFormContentType)
            throw OAuthException.InvalidRequest("Send the parameters as application/x-www-form-urlencoded.");
        try
        {
            return new OAuthParameters(await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false));
        }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or BadHttpRequestException)
        {
            throw OAuthException.InvalidRequest("The form body is malformed or too large.");
        }
    }

    internal string? Optional(string name)
    {
        if (!values.TryGetValue(name, out var found))
            return null;
        if (found.Count > 1)
        {
            throw name == "resource"
                ? new OAuthException("invalid_target", "Request one resource at a time.")
                : OAuthException.InvalidRequest($"The {name} parameter must not repeat.");
        }

        var value = found.ToString();
        if (value.Length > MaxValueLength)
            throw OAuthException.InvalidRequest($"The {name} parameter is too long.");
        if (!PlainText.IsStorable(value))
            throw OAuthException.InvalidRequest($"The {name} parameter contains invalid characters.");
        return value.Length == 0 ? null : value;
    }

    internal string Required(string name) =>
        Optional(name) ?? throw OAuthException.InvalidRequest($"The {name} parameter is required.");
}
