using System.Text.Json.Serialization;

namespace Larasharp.Framework.Http.Exceptions;

/// <summary>
/// The body of every error response: Laravel's <c>message</c>, a fixed <c>code</c>, and the <c>request_id</c>.
/// Field errors appear only for validation, and exception details only in development.
/// </summary>
internal sealed record ErrorBody(string Message, string Code, string RequestId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string[]>? Errors { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Exception { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? File { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Line { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Trace { get; init; }
}
