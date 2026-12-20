using Larasharp.Framework.OpenApi;
using Larasharp.Tests.Feature.Http;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.OpenApi;

/// <summary>Proves the breaking-change and bounds checks against a separate fixture document.</summary>
public sealed class ContractComparisonTests
{
    private const string Input = "components|schemas|ItemInput|properties";
    private const string Output = "components|schemas|Item|properties";

    public static TheoryData<string, string> Additions => new()
    {
        { "paths|/v1/items/{item}", """{"delete":{"responses":{"204":{"description":"Deleted"}}}}""" },
        { "paths|/v1/items/{item}|get|responses|200|content", """{"text/plain":{"schema":{"type":"string"}}}""" },
        { Input, """{"note":{"type":"string","maxLength":200}}""" },
        { Output, """{"note":{"type":"string"}}""" },
        { Input + "|name", """{"maxLength":80}""" },
        { Output + "|count", """{"type":"integer"}""" },
        { Input + "|kind", """{"enum":["small","large","huge"]}""" },
    };

    public static TheoryData<string, string, string, string> Breaks => new()
    {
        { "paths|/v1/items", """{"post":null}""", "POST /v1/items", ContractIssueKinds.Removed },
        { "paths|/v1/items/{item}|get|responses|200", """{"content":null}""", "GET /v1/items/{item} response 200 application/json", ContractIssueKinds.Removed },
        { "paths|/v1/items/{item}|get|responses|200|content|application/json", """{"schema":null}""", "GET /v1/items/{item} response 200", ContractIssueKinds.Removed },
        { Output, """{"name":null,"title":{"type":"string"}}""", "GET /v1/items/{item} response 200.name", ContractIssueKinds.Removed },
        { Input, """{"name":null,"title":{"type":"string","maxLength":50}}""", "POST /v1/items body.name", ContractIssueKinds.Removed },
        { Output + "|id", """{"type":"string","format":null}""", "GET /v1/items/{item} response 200.id", ContractIssueKinds.TypeChanged },
        { Input + "|count", """{"type":"integer"}""", "POST /v1/items body.count", ContractIssueKinds.TypeChanged },
        { Input + "|name", """{"maxLength":40}""", "POST /v1/items body.name", ContractIssueKinds.Tightened },
        { Input + "|count", """{"minimum":2}""", "POST /v1/items body.count", ContractIssueKinds.Tightened },
        { Input + "|tags", """{"maxItems":4}""", "POST /v1/items body.tags", ContractIssueKinds.Tightened },
        { Input + "|name", """{"pattern":"^[a-z]+$"}""", "POST /v1/items body.name", ContractIssueKinds.Tightened },
        { Input + "|kind", """{"enum":["small"]}""", "POST /v1/items body.kind", ContractIssueKinds.Tightened },
        { "components|schemas|ItemInput", """{"required":["name","count"]}""", "POST /v1/items body.count", ContractIssueKinds.NewlyRequired },
        { "components|schemas|Item", """{"required":["id"]}""", "POST /v1/items response 201.name", ContractIssueKinds.NoLongerReturned },
    };

    [Theory]
    [InlineData("""{"required":false}""")]
    [InlineData("""{"required":false,"content":null}""")]
    public void RequiringAnExistingBodyBreaksClients(string patch)
    {
        var optional = Patched("paths|/v1/items|post|requestBody", patch);
        Assert.Contains(new ContractIssue("POST /v1/items body", ContractIssueKinds.NewlyRequired),
            ContractComparison.Compare(optional, Fixture()));
    }

    [Fact]
    public void TheFixtureIsCompatibleWithItselfAndBounded()
    {
        var fixture = Fixture();
        Assert.Empty(ContractComparison.Compare(fixture, Fixture()));
        Assert.Empty(ContractBounds.Check(fixture));
    }

    [Theory]
    [MemberData(nameof(Additions))]
    public void AdditionsPass(string path, string patch)
    {
        Assert.Empty(ContractComparison.Compare(Fixture(), Patched(path, patch)));
    }

    [Theory]
    [MemberData(nameof(Breaks))]
    public void BreakingChangesFail(string path, string patch, string location, string kind)
    {
        Assert.Contains(new ContractIssue(location, kind), ContractComparison.Compare(Fixture(), Patched(path, patch)));
    }

    [Theory]
    [InlineData(Input + "|name", """{"maxLength":null}""", "POST /v1/items body.name")]
    [InlineData(Input + "|count", """{"maximum":null}""", "POST /v1/items body.count")]
    [InlineData(Input + "|tags", """{"maxItems":null}""", "POST /v1/items body.tags")]
    [InlineData(Input + "|tags|items", """{"maxLength":null}""", "POST /v1/items body.tags[]")]
    [InlineData("paths|/v1/items/{item}|get|parameters|1|schema", """{"maxLength":null}""", "GET /v1/items/{item} query fields")]
    public void MissingCapsFail(string path, string patch, string location)
    {
        Assert.Contains(new ContractIssue(location, ContractIssueKinds.Unbounded), ContractBounds.Check(Patched(path, patch)));
    }

    [Fact]
    public void CanonicalOutputSortsKeysAndRequiredLists()
    {
        var document = ValidationTests.Parse("""{"b":1,"a":{"required":["z","a"],"d":[3,1]}}""");
        Assert.Equal("{\n  \"a\": {\n    \"d\": [\n      3,\n      1\n    ],\n    \"required\": [\n      \"a\",\n      \"z\"\n    ]\n  },\n  \"b\": 1\n}\n", Contract.Serialize(document));
    }

    [Fact]
    public void ComparesInclusiveAndExclusiveNumericBoundsByEffectiveRange()
    {
        var exclusive = Patched(Input + "|count", """{"minimum":null,"exclusiveMinimum":1,"maximum":null,"exclusiveMaximum":10}""");
        var inclusive = Fixture();

        // Widening exclusiveMinimum: 1 -> minimum: 1 and exclusiveMaximum: 10 -> maximum: 10 is compatible.
        Assert.Empty(ContractComparison.Compare(exclusive, inclusive));

        // Tightening minimum: 1 -> exclusiveMinimum: 1 is breaking.
        Assert.Contains(new ContractIssue("POST /v1/items body.count", ContractIssueKinds.Tightened),
            ContractComparison.Compare(inclusive, Patched(Input + "|count", """{"minimum":null,"exclusiveMinimum":1}""")));

        // Tightening maximum: 10 -> exclusiveMaximum: 10 is breaking.
        Assert.Contains(new ContractIssue("POST /v1/items body.count", ContractIssueKinds.Tightened),
            ContractComparison.Compare(inclusive, Patched(Input + "|count", """{"maximum":null,"exclusiveMaximum":10}""")));

        // Tightening exclusiveMinimum: 1 -> minimum: 2 is breaking.
        Assert.Contains(new ContractIssue("POST /v1/items body.count", ContractIssueKinds.Tightened),
            ContractComparison.Compare(exclusive, Patched(Input + "|count", """{"minimum":2,"maximum":10}""")));

        // Tightening exclusiveMaximum: 10 -> maximum: 9 is breaking.
        Assert.Contains(new ContractIssue("POST /v1/items body.count", ContractIssueKinds.Tightened),
            ContractComparison.Compare(exclusive, Patched(Input + "|count", """{"minimum":1,"maximum":9}""")));
    }

    [Theory]
    [InlineData("components|schemas|ItemInput", "POST /v1/items body.*", ContractIssueKinds.Tightened, true)]
    [InlineData("components|schemas|Item", "GET /v1/items/{item} response 200.*", ContractIssueKinds.TypeChanged, false)]
    public void AdditionalPropertiesTransitionsRespectInputAndOutputDirection(
        string schemaPath,
        string location,
        string expectedKind,
        bool breakingWhenTightening)
    {
        var allowAny = Patched(schemaPath, """{"additionalProperties":null}""");
        var allowTrue = Patched(schemaPath, """{"additionalProperties":true}""");
        var disallow = Patched(schemaPath, """{"additionalProperties":false}""");
        var typed = Patched(schemaPath, """{"additionalProperties":{"type":"string","maxLength":10}}""");

        var tightening = new[] { (allowAny, disallow), (allowTrue, typed), (typed, disallow) };
        var widening = new[] { (disallow, typed), (disallow, allowAny), (typed, allowAny) };

        foreach (var (before, after) in breakingWhenTightening ? tightening : widening)
        {
            AssertIssue(before, after, location, expectedKind);
        }

        foreach (var (before, after) in breakingWhenTightening ? widening : tightening)
        {
            Assert.Empty(ContractComparison.Compare(before, after));
        }
    }

    [Fact]
    public void OutputEnumWideningBreaksClientsWhileNarrowingPasses()
    {
        var narrow = Patched(Output + "|name", """{"enum":["a","b"]}""");
        var wide = Patched(Output + "|name", """{"enum":["a","b","c"]}""");
        var unconstrained = Fixture();

        AssertIssue(narrow, wide, "GET /v1/items/{item} response 200.name", ContractIssueKinds.TypeChanged);
        AssertIssue(narrow, unconstrained, "GET /v1/items/{item} response 200.name", ContractIssueKinds.TypeChanged);
        Assert.Empty(ContractComparison.Compare(wide, narrow));
        Assert.Empty(ContractComparison.Compare(unconstrained, narrow));
    }

    [Fact]
    public void DualInclusiveAndExclusiveBoundsPickTheTighterBound()
    {
        var tighterInclusive = Patched(Input + "|count", """{"minimum":10,"exclusiveMinimum":5,"maximum":20,"exclusiveMaximum":25}""");
        Assert.Empty(ContractComparison.Compare(tighterInclusive, Patched(Input + "|count", """{"minimum":8,"maximum":20}""")));
        Assert.Empty(ContractComparison.Compare(tighterInclusive, Patched(Input + "|count", """{"minimum":10,"maximum":22}""")));
        AssertIssue(tighterInclusive, Patched(Input + "|count", """{"minimum":11,"maximum":20}"""), "POST /v1/items body.count", ContractIssueKinds.Tightened);
        AssertIssue(tighterInclusive, Patched(Input + "|count", """{"minimum":10,"maximum":19}"""), "POST /v1/items body.count", ContractIssueKinds.Tightened);
    }

    [Fact]
    public void NumericBoundsBeyondDecimalRangeAreParsedForBoundsAndComparison()
    {
        var wide = Patched(Input + "|count", """{"type":"number","minimum":-1e30,"maximum":1e30}""");
        var tighter = Patched(Input + "|count", """{"type":"number","minimum":-1e29,"maximum":1e30}""");

        Assert.Empty(ContractBounds.Check(wide));
        AssertIssue(wide, tighter, "POST /v1/items body.count", ContractIssueKinds.Tightened);
        Assert.Empty(ContractComparison.Compare(tighter, wide));
    }

    [Theory]
    [InlineData("name", "minLength", 2, 4)]
    [InlineData("tags", "minItems", 1, 3)]
    public void LowerBoundsTighteningFailsAndLooseningPasses(string field, string keyword, int low, int high)
    {
        var withLow = Patched(Input + "|" + field, $$"""{"{{keyword}}":{{low}}}""");
        var withHigh = Patched(Input + "|" + field, $$"""{"{{keyword}}":{{high}}}""");
        var location = "POST /v1/items body." + field;

        AssertIssue(Fixture(), withLow, location, ContractIssueKinds.Tightened);
        AssertIssue(withLow, withHigh, location, ContractIssueKinds.Tightened);
        Assert.Empty(ContractComparison.Compare(withHigh, withLow));
        Assert.Empty(ContractComparison.Compare(withLow, Fixture()));
    }

    private static void AssertIssue(JsonObject before, JsonObject after, string location, string kind) =>
        Assert.Contains(new ContractIssue(location, kind), ContractComparison.Compare(before, after));

    internal static JsonObject Fixture() => Contract.Read(Path.Combine(AppContext.BaseDirectory, "Http", "Fixtures", "contract-base.json"));

    /// <summary>Merges a JSON object into the node at a <c>|</c>-separated path; a <c>null</c> value removes the key.</summary>
    private static JsonObject Patched(string path, string patch)
    {
        var document = Fixture();
        JsonNode target = document;
        foreach (var segment in Segments(path))
        {
            target = target is JsonArray list ? list[int.Parse(segment, System.Globalization.CultureInfo.InvariantCulture)]! : target[segment]!;
        }

        foreach (var (key, value) in ValidationTests.Parse(patch))
        {
            if (value is null)
            {
                target.AsObject().Remove(key);
            }
            else
            {
                target[key] = value.DeepClone();
            }
        }

        return document;
    }

    private static string[] Segments(string path) => path.Split('|');
}
