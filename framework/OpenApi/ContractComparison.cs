using System.Text.Json.Nodes;

namespace Larasharp.Framework.OpenApi;

/// <summary>
/// Finds breaking changes between a released contract and the current one.
/// Additions pass; removals, renames, type changes, tighter inputs and newly required inputs fail.
/// </summary>
public sealed class ContractComparison
{
    private static readonly string[] UpperBounds = ["maxLength", "maxItems"];
    private static readonly string[] LowerBounds = ["minLength", "minItems"];

    private readonly JsonObject released;
    private readonly JsonObject current;
    private readonly List<ContractIssue> issues = [];
    private readonly HashSet<string> visited = new(StringComparer.Ordinal);

    private ContractComparison(JsonObject released, JsonObject current, HashSet<string>? inheritedVisited = null)
    {
        this.released = released;
        this.current = current;
        if (inheritedVisited is not null)
        {
            foreach (var item in inheritedVisited)
                visited.Add(item);
        }
    }

    /// <summary>Returns every breaking change from <paramref name="released"/> to <paramref name="current"/>.</summary>
    public static IReadOnlyList<ContractIssue> Compare(JsonObject released, JsonObject current)
    {
        ArgumentNullException.ThrowIfNull(released);
        ArgumentNullException.ThrowIfNull(current);
        var comparison = new ContractComparison(released, current);
        var operations = ContractSchema.OperationsWithPath(current)
            .ToDictionary(item => item.Location, item => (item.PathItem, item.Operation), StringComparer.Ordinal);
        foreach (var (location, pathItem, operation) in ContractSchema.OperationsWithPath(released))
        {
            if (operations.TryGetValue(location, out var next))
                comparison.Operation(location, pathItem, operation, next.PathItem, next.Operation);
            else
                comparison.Add(location, ContractIssueKinds.Removed);
        }
        return comparison.issues;
    }

    private void Operation(string location, JsonObject beforePath, JsonObject before, JsonObject afterPath, JsonObject after)
    {
        Parameters(location, beforePath, before, afterPath, after);
        Body(location + " body",
            ContractSchema.ResolveComponent(released, before["requestBody"], "requestBodies"),
            ContractSchema.ResolveComponent(current, after["requestBody"], "requestBodies"));
        var responses = after["responses"] as JsonObject ?? [];
        foreach (var (status, response) in before["responses"] as JsonObject ?? [])
        {
            var at = location + " response " + status;
            if (responses[status] is not { } next)
            {
                Add(at, ContractIssueKinds.Removed);
                continue;
            }
            Content(at,
                ContractSchema.ResolveComponent(released, response, "responses"),
                ContractSchema.ResolveComponent(current, next, "responses"),
                input: false);
        }
    }

    private void Parameters(string location, JsonObject beforePath, JsonObject before, JsonObject afterPath, JsonObject after)
    {
        var old = ContractSchema.Parameters(released, beforePath, before);
        var next = ContractSchema.Parameters(current, afterPath, after);
        foreach (var (key, parameter) in old)
        {
            if (next.TryGetValue(key, out var match))
                Root(location + " " + key, parameter["schema"], match["schema"], input: true);
            else
                Add(location + " " + key, ContractIssueKinds.Removed);
        }
        foreach (var (key, parameter) in next)
        {
            var wasRequired = old.TryGetValue(key, out var previous) && IsTrue(previous["required"]);
            if (IsTrue(parameter["required"]) && !wasRequired)
                Add(location + " " + key, ContractIssueKinds.NewlyRequired);
        }
    }

    private void Body(string location, JsonNode? before, JsonNode? after)
    {
        if (!IsTrue(before?["required"]) && IsTrue(after?["required"]))
            Add(location, ContractIssueKinds.NewlyRequired);
        if (before is not null && after is null)
            Add(location, ContractIssueKinds.Removed);
        else
            Content(location, before, after, input: true);
    }

    private void Content(string location, JsonNode? before, JsonNode? after, bool input)
    {
        foreach (var (media, description) in before?["content"] as JsonObject ?? [])
        {
            var at = location + " " + media;
            if (after?["content"]?[media] is not { } next)
                Add(at, ContractIssueKinds.Removed);
            else
                Root(media == "application/json" ? location : at, description?["schema"], next["schema"], input);
        }
    }

    private void Root(string location, JsonNode? before, JsonNode? after, bool input)
    {
        visited.Clear();
        Schema(location, before, after, input);
    }

    private void Schema(string location, JsonNode? before, JsonNode? after, bool input)
    {
        if (before is null || after is null)
        {
            MissingSchema(location, before, after, input);
            return;
        }
        if (ContractSchema.View(released, before) is not { } old || ContractSchema.View(current, after) is not { } next)
            return;
        Types(location, old, next, input);
        var key = VisitedKey(old, next, input);
        if (key is not null && !visited.Add(key))
            return;
        try
        {
            CompareSchemaBody(location, old, next, input);
        }
        finally
        {
            if (key is not null)
                visited.Remove(key);
        }
    }

    private static string? VisitedKey(ContractSchema old, ContractSchema next, bool input) =>
        old.Reference is not null || next.Reference is not null
            ? (old.Reference ?? string.Empty) + "|" + (next.Reference ?? string.Empty) + "|" + input
            : null;

    private void CompareSchemaBody(string location, ContractSchema old, ContractSchema next, bool input)
    {
        if (input)
            Bounds(location, old, next);
        Properties(location, old, next, input);
        Schema(location + "[]", old.Value["items"], next.Value["items"], input);
        AdditionalProperties(location, old, next, input);
        CompareUnions(location, old, next, input);
    }

    private void CompareUnions(string location, ContractSchema old, ContractSchema next, bool input)
    {
        var oldBranches = UnionBranches(old.Value);
        var nextBranches = UnionBranches(next.Value);
        if (oldBranches is null && nextBranches is null)
            return;

        var oldSet = oldBranches ?? [old.Value];
        var nextSet = nextBranches ?? [next.Value];
        if (input)
        {
            foreach (var branch in oldSet)
                RequireCompatibleMatch(location, branch, nextSet, input: true);
            return;
        }

        foreach (var branch in nextSet)
            RequireCompatibleMatch(location, branch, oldSet, input: false);
    }

    private void RequireCompatibleMatch(string location, JsonNode requiredBranch, List<JsonNode> candidates, bool input)
    {
        List<ContractIssue>? bestIssues = null;
        foreach (var candidate in candidates)
        {
            var probe = new ContractComparison(released, current, visited);
            if (input)
                probe.Schema(location, requiredBranch, candidate, input: true);
            else
                probe.Schema(location, candidate, requiredBranch, input: false);

            if (probe.issues.Count == 0)
                return;

            if (bestIssues is null || probe.issues.Count < bestIssues.Count)
                bestIssues = probe.issues;
        }

        if (bestIssues is { Count: > 0 })
            issues.AddRange(bestIssues);
        else
            Add(location, ContractIssueKinds.TypeChanged);
    }

    private static List<JsonNode>? UnionBranches(JsonObject schema)
    {
        if ((schema["anyOf"] ?? schema["oneOf"]) is not JsonArray raw)
            return null;
        var branches = raw.Where(item => item is not null && item["type"]?.ToString() != "null").Select(item => item!).ToList();
        return branches.Count > 0 ? branches : null;
    }

    private void AdditionalProperties(string location, ContractSchema old, ContractSchema next, bool input)
    {
        var (before, beforeSchema) = AdditionalPropertyState(old.Value["additionalProperties"]);
        var (after, afterSchema) = AdditionalPropertyState(next.Value["additionalProperties"]);
        var at = location + ".*";
        if (beforeSchema is not null && afterSchema is not null)
            Schema(at, beforeSchema, afterSchema, input);
        else if (input && after < before)
            Add(at, ContractIssueKinds.Tightened);
        else if (!input && after > before)
            Add(at, ContractIssueKinds.TypeChanged);
    }

    private static (int Rank, JsonObject? Schema) AdditionalPropertyState(JsonNode? node) => node switch
    {
        JsonObject schema => (1, schema),
        JsonValue value when value.TryGetValue<bool>(out var allowed) && !allowed => (0, null),
        _ => (2, null),
    };

    private void MissingSchema(string location, JsonNode? before, JsonNode? after, bool input)
    {
        if (before is not null)
            Add(location, ContractIssueKinds.Removed);
        else if (input && after is not null)
            Add(location, ContractIssueKinds.Tightened);
    }

    private void Types(string location, ContractSchema old, ContractSchema next, bool input)
    {
        var compatible = input ? Widens(old.Types, next.Types) : Widens(next.Types, old.Types);
        if (!compatible || old.Text("format") != next.Text("format") || !input && !Widens(Values(next), Values(old)))
            Add(location, ContractIssueKinds.TypeChanged);
        if (input && !Widens(Values(old), Values(next)))
            Add(location, ContractIssueKinds.Tightened);
    }

    private static bool Widens(IReadOnlySet<string> narrow, IReadOnlySet<string> wide) =>
        wide.Count == 0 || narrow.Count > 0 && wide.IsSupersetOf(narrow);

    private static HashSet<string> Values(ContractSchema schema) =>
        (schema.Value["enum"] as JsonArray ?? []).Select(item => item?.ToJsonString() ?? "null").ToHashSet(StringComparer.Ordinal);

    private void Bounds(string location, ContractSchema old, ContractSchema next)
    {
        var tighter = ScalarBoundsTightened(old, next)
            || PatternsTightened(old, next)
            || MultipleOfTightened(old.Bound("multipleOf"), next.Bound("multipleOf"))
            || IsTrue(next.Value["uniqueItems"]) && !IsTrue(old.Value["uniqueItems"]);
        if (tighter)
            Add(location, ContractIssueKinds.Tightened);
    }

    private static bool ScalarBoundsTightened(ContractSchema old, ContractSchema next) =>
        UpperBounds.Any(name => next.Number(name) is { } bound && !(old.Number(name) <= bound))
        || LowerBounds.Any(name => next.Number(name) is { } bound && !(old.Number(name) >= bound))
        || TighterBound(NumericBound(old, "minimum", "exclusiveMinimum", lower: true), NumericBound(next, "minimum", "exclusiveMinimum", lower: true), lower: true)
        || TighterBound(NumericBound(old, "maximum", "exclusiveMaximum", lower: false), NumericBound(next, "maximum", "exclusiveMaximum", lower: false), lower: false);

    private bool PatternsTightened(ContractSchema old, ContractSchema next)
    {
        var oldPatterns = old.AllPatterns(released);
        var nextPatterns = next.AllPatterns(current);
        return nextPatterns.Any(pattern => !oldPatterns.Contains(pattern));
    }

    private static bool MultipleOfTightened(ContractSchema.BoundNumber? old, ContractSchema.BoundNumber? next)
    {
        if (next is not { } currentStep)
            return false;
        if (old is not { } previousStep || currentStep.Value <= 0)
            return true;
        if (previousStep.Exact is { } prevDec && currentStep.Exact is { } nextDec)
            return nextDec <= 0 || prevDec % nextDec != 0;
        var ratio = previousStep.Value / currentStep.Value;
        return Math.Abs(ratio - Math.Round(ratio)) > 1e-9;
    }

    private static (ContractSchema.BoundNumber Value, bool Exclusive)? NumericBound(ContractSchema schema, string inclusive, string exclusive, bool lower) =>
        (schema.Bound(inclusive), schema.Bound(exclusive)) switch
        {
            ({ } inc, { } exc) => TighterBound((inc, false), (exc, true), lower) ? (exc, true) : (inc, false),
            ({ } inc, null) => (inc, false),
            (null, { } exc) => (exc, true),
            _ => null,
        };

    private static bool TighterBound((ContractSchema.BoundNumber Value, bool Exclusive)? old, (ContractSchema.BoundNumber Value, bool Exclusive)? next, bool lower)
    {
        if (next is not { } current)
            return false;
        if (old is not { } previous)
            return true;
        var order = current.Value.CompareTo(previous.Value);
        return order == 0 ? current.Exclusive && !previous.Exclusive : lower ? order > 0 : order < 0;
    }

    private void Properties(string location, ContractSchema old, ContractSchema next, bool input)
    {
        var properties = next.Properties ?? [];
        foreach (var (name, schema) in old.Properties ?? [])
        {
            if (properties[name] is { } match)
                Schema(location + "." + name, schema, match, input);
            else
                Add(location + "." + name, ContractIssueKinds.Removed);
        }
        var (from, to, kind) = input
            ? (old.Required, next.Required, ContractIssueKinds.NewlyRequired)
            : (next.Required, old.Required, ContractIssueKinds.NoLongerReturned);
        foreach (var name in to.Except(from, StringComparer.Ordinal))
            Add(location + "." + name, kind);
    }

    private static bool IsTrue(JsonNode? node) => node?.GetValue<bool>() == true;

    private void Add(string location, string kind) => issues.Add(new ContractIssue(location, kind));
}
