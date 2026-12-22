using Larasharp.Framework.Http.ContentNegotiation;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Larasharp.Framework.Http.Client;

/// <summary>Buffered outbound HTTP response with status helpers, header lookup, and JSON decoding.</summary>
public sealed class HttpClientResponse
{
    internal static readonly JsonSerializerOptions DefaultJsonOptions = CreateDefaultJsonOptions();
    internal static readonly HttpClientResponse Empty = new(
        HttpStatusCode.InternalServerError,
        ReadOnlyMemory<byte>.Empty,
        string.Empty,
        null,
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase),
        null,
        null,
        DefaultJsonOptions);

    private readonly JsonSerializerOptions jsonOptions;

    internal HttpClientResponse(
        HttpStatusCode statusCode,
        ReadOnlyMemory<byte> bytes,
        string body,
        string? contentType,
        IReadOnlyDictionary<string, string[]> headers,
        Uri? requestUri,
        HttpMethod? requestMethod,
        JsonSerializerOptions? jsonOptions = null)
    {
        StatusCode = statusCode;
        Status = (int)statusCode;
        Bytes = bytes;
        Body = body;
        ContentType = contentType;
        Headers = headers;
        RequestUri = requestUri;
        RequestMethod = requestMethod;
        this.jsonOptions = jsonOptions ?? DefaultJsonOptions;
    }

    /// <summary>The numeric HTTP status code.</summary>
    public int Status { get; }

    /// <summary>The HTTP status code.</summary>
    public HttpStatusCode StatusCode { get; }

    /// <summary>True when <see cref="Status"/> is between 200 and 299.</summary>
    public bool Successful => Status is >= 200 and <= 299;

    /// <summary>True when <see cref="Status"/> is 200.</summary>
    public bool Ok => Status == 200;

    /// <summary>True when <see cref="Status"/> is 201.</summary>
    public bool Created => Status == 201;

    /// <summary>True when <see cref="Status"/> is 204.</summary>
    public bool NoContent => Status == 204;

    /// <summary>True when <see cref="Status"/> is between 300 and 399.</summary>
    public bool Redirect => Status is >= 300 and <= 399;

    /// <summary>True when <see cref="Status"/> is 400 or greater.</summary>
    public bool Failed => Status >= 400;

    /// <summary>True when <see cref="Status"/> is between 400 and 499.</summary>
    public bool ClientError => Status is >= 400 and <= 499;

    /// <summary>True when <see cref="Status"/> is between 500 and 599.</summary>
    public bool ServerError => Status is >= 500 and <= 599;

    /// <summary>The decoded response body text.</summary>
    public string Body { get; }

    /// <summary>The raw response body bytes.</summary>
    public ReadOnlyMemory<byte> Bytes { get; }

    /// <summary>The response media type, if present.</summary>
    public string? ContentType { get; }

    /// <summary>All response and content headers (case-insensitive).</summary>
    public IReadOnlyDictionary<string, string[]> Headers { get; }

    /// <summary>The final request URI.</summary>
    public Uri? RequestUri { get; }

    /// <summary>The HTTP method used for the request.</summary>
    public HttpMethod? RequestMethod { get; }

    /// <summary>Returns the header values joined with <c>, </c>, or null if absent.</summary>
    public string? Header(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Headers.TryGetValue(name, out var values) && values.Length > 0
            ? string.Join(", ", values)
            : null;
    }

    /// <summary>Deserializes the JSON response body using Larasharp's HTTP JSON defaults unless overridden.</summary>
    public T? Json<T>(JsonSerializerOptions? options = null)
    {
        if (Bytes.IsEmpty)
            return default;
        return JsonSerializer.Deserialize<T>(Bytes.Span, options ?? jsonOptions);
    }

    /// <summary>Parses the response body as a <see cref="System.Text.Json.Nodes.JsonNode"/>.</summary>
    public JsonNode? JsonNode()
    {
        if (Bytes.IsEmpty)
            return null;
        return System.Text.Json.Nodes.JsonNode.Parse(Bytes.Span);
    }

    /// <summary>Deserializes a TOON response body using Larasharp's HTTP JSON defaults unless overridden.</summary>
    public T? Toon<T>(JsonSerializerOptions? options = null) =>
        Bytes.IsEmpty ? default : ToonCodec.Decode<T>(Body, options ?? jsonOptions);

    /// <summary>Decodes a TOON response body into a <see cref="System.Text.Json.Nodes.JsonNode"/>.</summary>
    public JsonNode? ToonNode() =>
        Bytes.IsEmpty ? null : ToonCodec.DecodeNode(Body);

    /// <summary>Deserializes the response body as TOON when <see cref="ContentType"/> is TOON, or JSON otherwise.</summary>
    public T? Data<T>(JsonSerializerOptions? options = null) =>
        MediaTypes.IsToon(ContentType) ? Toon<T>(options) : Json<T>(options);

    /// <summary>Throws <see cref="HttpClientException"/> when <see cref="Failed"/> is true; otherwise returns this response.</summary>
    public HttpClientResponse Throw()
    {
        if (Failed)
            throw new HttpClientException(this);
        return this;
    }

    /// <summary>Invokes <paramref name="onError"/> and throws <see cref="HttpClientException"/> when <see cref="Failed"/> is true.</summary>
    public HttpClientResponse Throw(Action<HttpClientResponse, HttpClientException> onError)
    {
        ArgumentNullException.ThrowIfNull(onError);
        if (!Failed)
            return this;
        var error = new HttpClientException(this);
        onError(this, error);
        throw error;
    }

    internal static async Task<HttpClientResponse> FromAsync(
        HttpResponseMessage message,
        HttpRequestMessage request,
        JsonSerializerOptions jsonOptions,
        CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        CopyHeaders(message.Headers, headers);

        byte[] bytes = [];
        string? contentType = null;
        Encoding encoding = Encoding.UTF8;
        if (message.Content is not null)
        {
            CopyHeaders(message.Content.Headers, headers);
            contentType = message.Content.Headers.ContentType?.MediaType;
            encoding = ResolveEncoding(message.Content.Headers.ContentType?.CharSet);
            bytes = await message.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }

        var body = bytes.Length == 0 ? string.Empty : encoding.GetString(bytes);
        var uri = message.RequestMessage?.RequestUri ?? request.RequestUri;
        var method = message.RequestMessage?.Method ?? request.Method;
        return new HttpClientResponse(message.StatusCode, bytes, body, contentType, headers, uri, method, jsonOptions);
    }

    private static void CopyHeaders(IEnumerable<KeyValuePair<string, IEnumerable<string>>> source, Dictionary<string, string[]> target)
    {
        foreach (var (key, values) in source)
        {
            var incoming = values.ToArray();
            target[key] = target.TryGetValue(key, out var existing)
                ? [.. existing, .. incoming]
                : incoming;
        }
    }

    private static Encoding ResolveEncoding(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
            return Encoding.UTF8;
        try
        {
            return Encoding.GetEncoding(charset.Trim('"'));
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }

    internal static JsonSerializerOptions ForOutbound(JsonSerializerOptions? source) =>
        source is null
            ? DefaultJsonOptions
            : source.UnmappedMemberHandling == JsonUnmappedMemberHandling.Skip
                ? source
                : new JsonSerializerOptions(source)
                {
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
                };

    private static JsonSerializerOptions CreateDefaultJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DictionaryKeyPolicy = null,
            NumberHandling = JsonNumberHandling.Strict,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
        return options;
    }
}
