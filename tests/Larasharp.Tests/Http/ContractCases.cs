using System.Text.Json.Nodes;
using Larasharp.Host.Http;

namespace Larasharp.Tests.Http;

/// <summary>One request generated from the contract, with the field the server must reject, or none for the valid baseline.</summary>
internal sealed record ContractCase(string Name, string Method, string Path, JsonObject Body, string? Field);

/// <summary>
/// Generates a valid body for each JSON operation and, from it, a missing, extra, oversized and wrong-type case per field.
/// Strings with a pattern need a sample, because a pattern cannot be satisfied blindly.
/// </summary>
internal sealed class ContractCases(JsonObject document, IReadOnlyDictionary<string, JsonNode> samples)
{
    private const string Extra = "unexpected_field";

    public IEnumerable<ContractCase> For(string location)
    {
        var operation = ContractSchema.Operations(document).Single(item => item.Location == location).Operation;
        var (method, path) = (location[..location.IndexOf(' ', StringComparison.Ordinal)], location[(location.IndexOf(' ', StringComparison.Ordinal) + 1)..]);
        var schema = ContractSchema.View(document, ContractSchema.Body(operation))!;
        var valid = (JsonObject)Sample(schema, string.Empty);
        yield return new ContractCase("valid", method, path, valid, null);
        foreach (var item in Mutations(schema, valid, string.Empty))
        {
            yield return item with { Method = method, Path = path };
        }
    }

    private IEnumerable<ContractCase> Mutations(ContractSchema schema, JsonObject valid, string prefix)
    {
        yield return Case("extra " + prefix + Extra, valid, prefix, root => root[Extra] = "x", prefix + Extra);
        foreach (var (name, node) in schema.Properties ?? [])
        {
            var field = prefix + name;
            var property = ContractSchema.View(document, node)!;
            if (schema.Required.Contains(name))
            {
                yield return Case("missing " + field, valid, prefix, root => root.Remove(name), field);
            }

            yield return Case("wrong type " + field, valid, prefix, root => root[name] = WrongType(property), field);
            if (Oversized(property, valid, prefix, name) is { } oversized)
            {
                yield return Case("oversized " + field, valid, prefix, root => root[name] = oversized, field);
            }

            if (property.Types.Contains("array") && ContractSchema.View(document, property.Value["items"]) is { Properties: not null } item)
            {
                foreach (var nested in Mutations(item, valid, field + ".0."))
                {
                    yield return nested;
                }
            }
        }
    }

    private static ContractCase Case(string name, JsonObject valid, string prefix, Action<JsonObject> change, string field)
    {
        var body = (JsonObject)valid.DeepClone();
        change((JsonObject)Navigate(body, prefix));
        return new ContractCase(name, string.Empty, string.Empty, body, field);
    }

    private static JsonNode Navigate(JsonObject body, string prefix)
    {
        JsonNode node = body;
        foreach (var segment in prefix.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            node = int.TryParse(segment, out var index) ? node[index]! : node[segment]!;
        }

        return node;
    }

    private JsonNode Sample(ContractSchema schema, string field)
    {
        if (samples.TryGetValue(field, out var sample))
        {
            return sample.DeepClone();
        }

        if (schema.Value["enum"] is JsonArray values)
        {
            return values[0]!.DeepClone();
        }

        if (schema.Properties is { } properties)
        {
            return new JsonObject(properties.Select(property =>
                KeyValuePair.Create(property.Key, (JsonNode?)Sample(ContractSchema.View(document, property.Value)!, Join(field, property.Key)))));
        }

        return schema.Types switch
        {
            var types when types.Contains("array") => new JsonArray(Sample(ContractSchema.View(document, schema.Value["items"])!, Join(field, "0"))),
            var types when types.Contains("integer") || types.Contains("number") => JsonValue.Create(schema.Number("minimum") ?? 1),
            var types when types.Contains("boolean") => JsonValue.Create(true),
            _ => String(schema, field),
        };
    }

    private static JsonValue String(ContractSchema schema, string field)
    {
        return schema.Text("pattern") is not null
            ? throw new InvalidOperationException($"Give a sample for {field}, because it has a pattern.")
            : schema.Text("format") switch
            {
                "date" => JsonValue.Create("2026-01-01"),
                "date-time" => JsonValue.Create("2026-01-01T00:00:00Z"),
                "uuid" => JsonValue.Create("01890a5d-ac96-774b-bcce-b302099a8057"),
                "email" => JsonValue.Create("a@example.com"),
                _ => JsonValue.Create(new string('a', (int)(schema.Number("minLength") ?? 1))),
            };
    }

    private static JsonValue WrongType(ContractSchema schema) =>
        schema.Types.Contains("string") ? JsonValue.Create(12345) : JsonValue.Create("not the right type");

    private static JsonNode? Oversized(ContractSchema schema, JsonObject valid, string prefix, string name)
    {
        if (schema.Number("maxLength") is { } length)
        {
            return JsonValue.Create(new string('a', (int)length + 1));
        }

        if (schema.Number("maxItems") is { } items)
        {
            var first = Navigate(valid, prefix)[name]![0]!;
            return new JsonArray([.. Enumerable.Range(0, (int)items + 1).Select(_ => first.DeepClone())]);
        }

        return schema.Number("maximum") is { } maximum ? JsonValue.Create(maximum + 1) : null;
    }

    private static string Join(string field, string name) => field.Length == 0 ? name : field + "." + name;
}
