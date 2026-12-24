using ModelContextProtocol.Protocol;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Larasharp.Framework.Mcp;

/// <summary>The result of a structured tool: an output value or an error. Both convert implicitly.</summary>
/// <typeparam name="TOutput">The output record.</typeparam>
[SuppressMessage("Usage", "CA2225:Operator overloads have named alternates", Justification = "The public constructors are the named alternates.")]
public sealed class McpStructuredResult<TOutput>
    where TOutput : class
{
    private readonly McpResult? error;

    /// <summary>Creates a successful result.</summary>
    public McpStructuredResult(TOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        Output = output;
    }

    /// <summary>Creates a failed result from <see cref="McpResult.Error(string)"/>.</summary>
    public McpStructuredResult(McpResult error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (!error.IsError)
            throw new ArgumentException("A structured tool returns its output record or McpResult.Error.", nameof(error));
        this.error = error;
    }

    /// <summary>Gets the output, or null when the call failed.</summary>
    public TOutput? Output { get; }

    public static implicit operator McpStructuredResult<TOutput>(TOutput output) => new(output);

    public static implicit operator McpStructuredResult<TOutput>(McpResult error) => new(error);

    internal CallToolResult ToProtocol(JsonTypeInfo<TOutput> type)
    {
        if (error is not null)
            return error.ToProtocol();
        var structured = JsonSerializer.SerializeToElement(Output!, type);
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = structured.GetRawText() }],
            StructuredContent = structured,
            IsError = false,
        };
    }
}
