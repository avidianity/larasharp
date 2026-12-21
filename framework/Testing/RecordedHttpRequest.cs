namespace Larasharp.Framework.Testing;

/// <summary>Snapshot of an outbound HTTP request captured by <see cref="FakeHttpClient"/>.</summary>
public sealed record RecordedHttpRequest(
    HttpMethod Method,
    Uri? Uri,
    IReadOnlyDictionary<string, string[]> Headers,
    string? ContentType,
    string Body)
{
    /// <summary>Returns the header values joined with <c>, </c>, or null if absent.</summary>
    public string? Header(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return Headers.TryGetValue(name, out var values) && values.Length > 0
            ? string.Join(", ", values)
            : null;
    }
}
