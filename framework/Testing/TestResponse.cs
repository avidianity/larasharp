using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Larasharp.Framework.Http.Client;
using Larasharp.Framework.Http.ContentNegotiation;

namespace Larasharp.Framework.Testing;

/// <summary>Fluent HTTP response wrapper providing Laravel-style status, header, JSON, validation, and TOON assertions.</summary>
public sealed class TestResponse
{
    private readonly JsonSerializerOptions jsonOptions;

    internal TestResponse(HttpClientResponse response, JsonSerializerOptions jsonOptions)
    {
        Response = response;
        this.jsonOptions = jsonOptions;
    }

    /// <summary>The underlying buffered <see cref="HttpClientResponse"/>.</summary>
    public HttpClientResponse Response { get; }

    public int Status => Response.Status;
    public HttpStatusCode StatusCode => Response.StatusCode;
    public string Body => Response.Body;
    public ReadOnlyMemory<byte> Bytes => Response.Bytes;
    public string? ContentType => Response.ContentType;
    public IReadOnlyDictionary<string, string[]> Headers => Response.Headers;

    public string? Header(string name) => Response.Header(name);
    public T? Json<T>(JsonSerializerOptions? options = null) => Response.Json<T>(options);
    public JsonNode? JsonNode() => Response.JsonNode();
    public string? JsonPath(string path) => JsonPath<string>(path);
    public T? JsonPath<T>(string path) => ReadPathValue<T>(ParseJsonRoot(), path);
    public T? Toon<T>(JsonSerializerOptions? options = null) => Response.Toon<T>(options);
    public JsonNode? ToonNode() => Response.ToonNode();
    public string? ToonPath(string path) => ToonPath<string>(path);
    public T? ToonPath<T>(string path) => ReadPathValue<T>(ParseToonRoot(), path);
    public T? Data<T>(JsonSerializerOptions? options = null) => Response.Data<T>(options);

    public TestResponse AssertStatus(int expected) =>
        Status == expected ? this : Fail($"Expected HTTP status {expected}, got {Status}.");

    public TestResponse AssertStatus(HttpStatusCode expected) => AssertStatus((int)expected);
    public TestResponse AssertSuccessful() => Response.Successful ? this : Fail($"Expected 2xx status, got {Status}.");
    public TestResponse AssertOk() => AssertStatus(200);
    public TestResponse AssertCreated() => AssertStatus(201);
    public TestResponse AssertAccepted() => AssertStatus(202);
    public TestResponse AssertNoContent() => AssertStatus(204);
    public TestResponse AssertBadRequest() => AssertStatus(400);
    public TestResponse AssertUnauthorized() => AssertStatus(401);
    public TestResponse AssertForbidden() => AssertStatus(403);
    public TestResponse AssertNotFound() => AssertStatus(404);
    public TestResponse AssertConflict() => AssertStatus(409);
    public TestResponse AssertUnprocessable() => AssertStatus(422);
    public TestResponse AssertTooManyRequests() => AssertStatus(429);
    public TestResponse AssertServerError() => Response.ServerError ? this : Fail($"Expected 5xx status, got {Status}.");

    public TestResponse AssertRedirect(string? expectedLocation = null)
    {
        if (!Response.Redirect)
            return Fail($"Expected 3xx redirect status, got {Status}.");
        return expectedLocation is null ? this : AssertHeader("Location", expectedLocation);
    }

    public TestResponse AssertHeader(string name, string? expectedValue = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var actual = Header(name);
        if (actual is null)
            return Fail($"Expected response header '{name}' to be present.");
        if (expectedValue is not null && !string.Equals(actual, expectedValue, StringComparison.Ordinal))
            return Fail($"Expected header '{name}' to equal '{expectedValue}', got '{actual}'.");
        return this;
    }

    public TestResponse AssertHeaderMissing(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var actual = Header(name);
        return actual is null ? this : Fail($"Expected response header '{name}' to be absent, found '{actual}'.");
    }

    public TestResponse AssertContentType(string expectedMediaType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedMediaType);
        return string.Equals(ContentType, expectedMediaType, StringComparison.OrdinalIgnoreCase)
            ? this
            : Fail($"Expected Content-Type '{expectedMediaType}', got '{ContentType ?? "<none>"}'.");
    }

    public TestResponse AssertSee(string expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        return Body.Contains(expected, StringComparison.Ordinal)
            ? this
            : Fail($"Expected response body to contain '{expected}'.");
    }

    public TestResponse AssertDontSee(string unexpected)
    {
        ArgumentNullException.ThrowIfNull(unexpected);
        return !Body.Contains(unexpected, StringComparison.Ordinal)
            ? this
            : Fail($"Expected response body not to contain '{unexpected}'.");
    }

    public TestResponse AssertJson()
    {
        if (!MediaTypes.IsJson(ContentType))
            return Fail($"Expected JSON Content-Type, got '{ContentType ?? "<none>"}'.");
        _ = ParseJsonRoot();
        return this;
    }

    public TestResponse AssertToon()
    {
        if (!MediaTypes.IsToon(ContentType))
            return Fail($"Expected TOON Content-Type, got '{ContentType ?? "<none>"}'.");
        var vary = Header("Vary");
        if (vary is null || !vary.Contains("Accept", StringComparison.OrdinalIgnoreCase))
            return Fail($"Expected TOON response to include 'Vary: Accept', got '{vary ?? "<none>"}'.");
        _ = ParseToonRoot();
        return this;
    }

    public TestResponse AssertJson(object expectedSubset)
    {
        ArgumentNullException.ThrowIfNull(expectedSubset);
        return AssertSubset(ParseJsonRoot(), expectedSubset, "JSON");
    }

    public TestResponse AssertExactJson(object expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var actual = ParseJsonRoot();
        var target = JsonAssertions.Serialize(expected, jsonOptions);
        return JsonAssertions.ValuesEqual(actual, target)
            ? this
            : Fail($"Expected exact JSON {JsonAssertions.Describe(target)}, got {JsonAssertions.Describe(actual)}.");
    }

    public TestResponse AssertJsonPath(string path, object? expected)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return AssertPathValue(ParseJsonRoot(), path, expected);
    }

    public TestResponse AssertJsonPath<T>(string path, Func<T?, bool> predicate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(predicate);
        var root = ParseJsonRoot();
        if (!JsonAssertions.TryResolvePath(root, path, out var node))
            return Fail($"JSON path '{path}' was not found.");
        var typed = node is null ? default : node.Deserialize<T>(jsonOptions);
        return predicate(typed)
            ? this
            : Fail($"JSON path '{path}' with value {JsonAssertions.Describe(node)} did not satisfy predicate.");
    }

    public TestResponse AssertJsonMissingPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return JsonAssertions.TryResolvePath(ParseJsonRoot(), path, out var found)
            ? Fail($"Expected JSON path '{path}' to be absent, found {JsonAssertions.Describe(found)}.")
            : this;
    }

    public TestResponse AssertJsonCount(int expectedCount, string? path = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(expectedCount);
        return AssertCount(ParseJsonRoot(), expectedCount, path);
    }

    public TestResponse AssertJsonStructure(params string[] expectedPaths)
    {
        ArgumentNullException.ThrowIfNull(expectedPaths);
        var root = ParseJsonRoot();
        foreach (var path in expectedPaths)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            if (!JsonAssertions.HasStructure(root, path))
                return Fail($"Expected JSON structure path '{path}' to exist.");
        }
        return this;
    }

    public TestResponse AssertJsonValidationErrors(params string[] fields) => AssertValidationErrors(ParseJsonRoot(), fields);

    public TestResponse AssertJsonValidationErrorFor(string field, string? expectedMessageSubstring = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        return AssertValidationErrorFor(ParseJsonRoot(), field, expectedMessageSubstring);
    }

    public TestResponse AssertOnlyJsonValidationErrors(params string[] fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var root = ParseJsonRoot();
        var errors = RequireErrorsObject(root);
        AssertValidationErrors(root, fields);
        var expectedSet = new HashSet<string>(fields, StringComparer.Ordinal);
        var unexpected = errors.Select(pair => pair.Key).Where(key => !expectedSet.Contains(key)).ToArray();
        return unexpected.Length == 0
            ? this
            : Fail($"Unexpected validation error field(s): {string.Join(", ", unexpected)}.");
    }

    public TestResponse AssertJsonMissingValidationErrors(params string[] fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var failure = JsonAssertions.FindUnexpectedValidationError(ParseJsonRoot(), fields);
        return failure is null ? this : Fail(failure);
    }

    public TestResponse AssertToon(object expectedSubset)
    {
        ArgumentNullException.ThrowIfNull(expectedSubset);
        return AssertSubset(ParseToonRoot(), expectedSubset, "TOON");
    }

    public TestResponse AssertToonPath(string path, object? expected)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return AssertPathValue(ParseToonRoot(), path, expected);
    }

    public TestResponse AssertToonCount(int expectedCount, string? path = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(expectedCount);
        return AssertCount(ParseToonRoot(), expectedCount, path);
    }

    public TestResponse AssertToonValidationErrors(params string[] fields) =>
        AssertValidationErrors(ParseToonRoot(), fields);

    private T? ReadPathValue<T>(JsonNode? root, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!JsonAssertions.TryResolvePath(root, path, out var node) || node is null)
            return default;
        return node.Deserialize<T>(jsonOptions);
    }

    private TestResponse AssertSubset(JsonNode? actual, object expectedSubset, string format)
    {
        var expectedNode = JsonAssertions.Serialize(expectedSubset, jsonOptions);
        return JsonAssertions.ContainsSubset(actual, expectedNode)
            ? this
            : Fail($"Expected {format} to contain subset {JsonAssertions.Describe(expectedNode)}.");
    }

    private TestResponse AssertPathValue(JsonNode? root, string path, object? expected)
    {
        if (!JsonAssertions.TryResolvePath(root, path, out var actual))
            return Fail($"Path '{path}' was not found.");
        var expectedNode = JsonAssertions.Serialize(expected, jsonOptions);
        return JsonAssertions.ValuesEqual(actual, expectedNode)
            ? this
            : Fail($"Expected path '{path}' to equal {JsonAssertions.Describe(expectedNode)}, got {JsonAssertions.Describe(actual)}.");
    }

    private TestResponse AssertCount(JsonNode? root, int expectedCount, string? path)
    {
        var target = root;
        if (!string.IsNullOrWhiteSpace(path) && !JsonAssertions.TryResolvePath(root, path, out target))
            return Fail($"Path '{path}' was not found.");
        var actualCount = JsonAssertions.CountNode(target, path ?? "$");
        return actualCount == expectedCount
            ? this
            : Fail($"Expected {expectedCount} item(s) at '{path ?? "$"}', found {actualCount}.");
    }

    private TestResponse AssertValidationErrors(JsonNode? root, string[] fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var errors = RequireErrorsObject(root);
        foreach (var field in fields)
        {
            if (!errors.TryGetPropertyValue(field, out var messages) || messages is not JsonArray array || array.Count == 0)
                return Fail($"Expected validation error for field '{field}'.");
        }
        return this;
    }

    private TestResponse AssertValidationErrorFor(JsonNode? root, string field, string? expectedMessageSubstring)
    {
        var errors = RequireErrorsObject(root);
        if (!errors.TryGetPropertyValue(field, out var node) || node is not JsonArray array || array.Count == 0)
            return Fail($"Expected validation error for field '{field}'.");
        if (expectedMessageSubstring is not null)
        {
            var matched = array.Select(item => item?.GetValue<string>() ?? string.Empty)
                .Any(message => message.Contains(expectedMessageSubstring, StringComparison.Ordinal));
            if (!matched)
                return Fail($"Validation error for '{field}' did not contain '{expectedMessageSubstring}'.");
        }
        return this;
    }

    private JsonObject RequireErrorsObject(JsonNode? root) =>
        root is JsonObject obj && obj["errors"] is JsonObject errors
            ? errors
            : throw CreateException("Response does not contain an 'errors' object.");

    private JsonNode? ParseJsonRoot()
    {
        try
        {
            return Response.JsonNode();
        }
        catch (JsonException error)
        {
            throw CreateException($"Response body is not valid JSON: {error.Message}");
        }
    }

    private JsonNode? ParseToonRoot()
    {
        try
        {
            return Response.ToonNode();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            throw CreateException($"Response body is not valid TOON: {error.Message}");
        }
    }

    private TestResponse Fail(string message) => throw CreateException(message);

    private TestAssertionException CreateException(string message)
    {
        var method = Response.RequestMethod?.Method ?? "HTTP";
        var uri = Response.RequestUri?.ToString() ?? "<unknown>";
        var snippet = Body.Length > 300 ? Body[..300] + "..." : Body;
        return new TestAssertionException(
            string.Create(CultureInfo.InvariantCulture, $"{message} [{method} {uri} -> {Status}] Body: {snippet}"),
            Response);
    }
}
