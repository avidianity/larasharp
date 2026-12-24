using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Larasharp.Framework.Mcp.Testing;

/// <summary>What a call returned, with assertions that chain.</summary>
public sealed class McpTestResult
{
    internal McpTestResult(IEnumerable<ContentBlock> content, bool isError, JsonElement? structured, Exception? exception = null)
    {
        Content = [.. content];
        IsError = isError;
        Structured = structured;
        Exception = exception;
        Text = string.Join('\n', Content.Select(ReadText).OfType<string>());
    }

    private McpTestResult(string message, Exception? exception)
    {
        Content = [];
        IsError = true;
        IsRefused = true;
        Text = message;
        Exception = exception;
    }

    /// <summary>Gets the content blocks.</summary>
    public IReadOnlyList<ContentBlock> Content { get; }

    /// <summary>Gets the text of every text block, one per line, or the error message.</summary>
    public string Text { get; }

    /// <summary>Gets a value indicating whether the call failed.</summary>
    public bool IsError { get; }

    /// <summary>Gets a value indicating whether the server refused the call, for example because the tool is hidden.</summary>
    public bool IsRefused { get; }

    /// <summary>Gets the structured output, if any.</summary>
    public JsonElement? Structured { get; }

    /// <summary>Gets the unhandled exception behind a generic error. Real clients never see it.</summary>
    public Exception? Exception { get; }

    /// <summary>Checks that the call succeeded.</summary>
    public McpTestResult AssertOk() => Check(!IsError, "Expected success, but the call failed");

    /// <summary>Checks that the tool returned an error the model can read.</summary>
    public McpTestResult AssertError() => Check(IsError && !IsRefused, "Expected a tool error");

    /// <summary>Checks that the server refused the call as unknown or invalid.</summary>
    public McpTestResult AssertRefused() => Check(IsRefused, "Expected a refused call");

    /// <summary>Checks that the text contains a value.</summary>
    public McpTestResult AssertSee(string expected) =>
        Check(Text.Contains(expected, StringComparison.Ordinal), $"Expected text containing '{expected}'");

    /// <summary>Checks that the text does not contain a value.</summary>
    public McpTestResult AssertDontSee(string unexpected) =>
        Check(!Text.Contains(unexpected, StringComparison.Ordinal), $"Expected text without '{unexpected}'");

    /// <summary>Checks that the structured output equals a JSON document. Property order does not matter.</summary>
    public McpTestResult AssertStructured([System.Diagnostics.CodeAnalysis.StringSyntax("Json")] string json) =>
        Check(
            Structured is { } actual && JsonNode.DeepEquals(JsonNode.Parse(actual.GetRawText()), JsonNode.Parse(json)),
            $"Expected structured output {json}");

    internal static McpTestResult Refused(McpProtocolException error, Exception? exception) => new(error.Message, exception);

    private static string? ReadText(ContentBlock block) => block switch
    {
        TextContentBlock text => text.Text,
        EmbeddedResourceBlock { Resource: TextResourceContents resource } => resource.Text,
        _ => null,
    };

    private McpTestResult Check(bool passed, string message) =>
        passed ? this : throw (Exception is null
            ? new McpAssertionException($"{message}. Result: {Text}")
            : new McpAssertionException($"{message}. Result: {Text}. Cause: {Exception.Message}", Exception));
}
