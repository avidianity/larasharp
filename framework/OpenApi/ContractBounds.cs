using System.Text.Json.Nodes;

namespace Larasharp.Framework.OpenApi;

/// <summary>
/// Fails every request input without a bound: a string without <c>maxLength</c>, an array without <c>maxItems</c>,
/// or a number without both a lower and an upper bound. Enums and fixed formats are bounded by definition.
/// </summary>
internal sealed class ContractBounds
{
    private static readonly HashSet<string> FixedFormats = new(["date", "date-time", "time", "uuid", "ipv4", "ipv6"], StringComparer.Ordinal);

    private readonly JsonObject document;
    private readonly List<ContractIssue> issues = [];
    private readonly HashSet<string> visited = new(StringComparer.Ordinal);

    private ContractBounds(JsonObject document) => this.document = document;

    /// <summary>Returns every unbounded input in the document.</summary>
    public static IReadOnlyList<ContractIssue> Check(JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var bounds = new ContractBounds(document);
        foreach (var (location, operation) in ContractSchema.Operations(document))
        {
            foreach (var (key, parameter) in ContractSchema.Parameters(operation))
            {
                if (parameter["in"]?.ToString() == "query")
                {
                    bounds.visited.Clear();
                    bounds.Input(location + " " + key, parameter["schema"]);
                }
            }

            bounds.visited.Clear();
            bounds.Input(location + " body", ContractSchema.Body(operation));
        }

        return bounds.issues;
    }

    private void Input(string location, JsonNode? node)
    {
        if (ContractSchema.View(document, node) is not { } schema)
        {
            return;
        }

        var reference = schema.Reference;
        if (reference is not null && !visited.Add(reference))
        {
            return;
        }

        try
        {
            if (!IsBounded(schema))
            {
                issues.Add(new ContractIssue(location, ContractIssueKinds.Unbounded));
            }

            foreach (var (property, value) in schema.Properties ?? [])
            {
                Input(location + "." + property, value);
            }

            Input(location + "[]", schema.Value["items"]);
            if (schema.Value["additionalProperties"] is JsonObject additional)
            {
                Input(location + ".*", additional);
            }
        }
        finally
        {
            if (reference is not null)
            {
                visited.Remove(reference);
            }
        }
    }

    private static bool IsBounded(ContractSchema schema)
    {
        var fixedValues = schema.Value["enum"] is not null || schema.Text("format") is { } format && FixedFormats.Contains(format);
        return fixedValues || HasTextBounds(schema) && HasNumberBounds(schema);
    }

    private static bool HasTextBounds(ContractSchema schema) =>
        (!schema.Types.Contains("string") || schema.Number("maxLength") is not null)
        && (!schema.Types.Contains("array") || schema.Number("maxItems") is not null);

    private static bool HasNumberBounds(ContractSchema schema) =>
        !(schema.Types.Contains("integer") || schema.Types.Contains("number"))
        || Has(schema, "minimum", "exclusiveMinimum") && Has(schema, "maximum", "exclusiveMaximum");

    private static bool Has(ContractSchema schema, string inclusive, string exclusive) =>
        schema.Bound(inclusive) is not null || schema.Bound(exclusive) is not null;
}
