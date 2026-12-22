using FluentValidation;
using Larasharp.Framework.Validation;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Pagination;
using Larasharp.Framework.OpenApi;
using Larasharp.Tests.Feature.Http;
using Larasharp.Tests.Support.Http;
using Larasharp.Tests.Support.OpenApi;
using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Feature.OpenApi;

public sealed class ContractTests
{
    private static readonly Dictionary<string, JsonNode> Samples = new(StringComparer.Ordinal) { ["code"] = "ABC" };

    [Fact]
    public async Task TheSnapshotMatchesTheProductionRoutes()
    {
        await using var app = Application.Configure().CreateContract();
        var generated = await Contract.GenerateAsync(app.Services, TestApi.Cancellation);
        var snapshot = Contract.Read(Path.Combine(AppContext.BaseDirectory, Contract.SnapshotPath));
        Assert.True(JsonNode.DeepEquals(snapshot, generated), "Run contract:generate. Generated:\n" + Contract.Serialize(generated));
        Assert.Empty(ContractBounds.Check(generated));
    }

    [Fact]
    public async Task GenerationIsDeterministic()
    {
        await using var first = TestApi.Create();
        await using var second = TestApi.Create();
        var one = Contract.Serialize(await Contract.GenerateAsync(first.Services, TestApi.Cancellation));
        var two = Contract.Serialize(await Contract.GenerateAsync(second.Services, TestApi.Cancellation));
        Assert.Equal(one, two);
        Assert.DoesNotContain("\r", one, StringComparison.Ordinal);
        Assert.DoesNotContain("servers", one, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValidatorRulesAppearInTheContract()
    {
        await using var app = TestApi.Create();
        var contract = await Contract.GenerateAsync(app.Services, TestApi.Cancellation);
        var create = contract["components"]!["schemas"]!["CreateWidget"]!;
        Assert.Equal("""["name","quantity"]""", create["required"]!.ToJsonString());
        Assert.False(create["additionalProperties"]!.GetValue<bool>());
        Assert.Equal(50, create["properties"]!["name"]!["maxLength"]!.GetValue<int>());
        Assert.Equal(1, create["properties"]!["name"]!["minLength"]!.GetValue<int>());
        Assert.Equal(1000, create["properties"]!["quantity"]!["maximum"]!.GetValue<int>());
        Assert.Equal("^[A-Z]{3}$", create["properties"]!["code"]!["pattern"]!.GetValue<string>());
        Assert.Equal(5, create["properties"]!["tags"]!["maxItems"]!.GetValue<int>());
        Assert.Equal(20, create["properties"]!["tags"]!["items"]!["maxLength"]!.GetValue<int>());
        Assert.Equal("""["count","sku"]""", contract["components"]!["schemas"]!["WidgetPart"]!["required"]!.ToJsonString());
        var update = contract["components"]!["schemas"]!["UpdateWidget"]!;
        Assert.Null(update["required"]);
        Assert.Equal(50, update["properties"]!["name"]!["maxLength"]!.GetValue<int>());
        Assert.Empty(ContractBounds.Check(contract));
    }

    [Fact]
    public async Task PatchFieldSchemaNullabilityMatchesInnerType()
    {
        await using var app = TestApi.Create();
        var contract = await Contract.GenerateAsync(app.Services, TestApi.Cancellation);
        var properties = contract["components"]!["schemas"]!["UpdateWidget"]!["properties"]!;

        var quantity = Assert.IsType<ContractSchema>(ContractSchema.View(contract, properties["quantity"]));
        Assert.Contains("integer", quantity.Types);
        Assert.DoesNotContain("null", quantity.Types);

        var name = Assert.IsType<ContractSchema>(ContractSchema.View(contract, properties["name"]));
        Assert.Contains("string", name.Types);
        Assert.DoesNotContain("null", name.Types);

        var notes = Assert.IsType<ContractSchema>(ContractSchema.View(contract, properties["notes"]));
        Assert.Contains("string", notes.Types);
        Assert.Contains("null", notes.Types);
    }

    [Fact]
    public async Task RepeatedLengthAndItemRulesKeepTheTightestBounds()
    {
        var properties = await WidgetPropertiesAsync(validator =>
        {
            validator.RuleFor(widget => widget.Name).Length(3, 8).Length(1, 20);
            validator.RuleFor(widget => widget.Notes).MaximumLength(0);
            validator.RuleFor(widget => widget.Code).MaximumLength(8).MinimumLength(2);
            validator.RuleFor(widget => widget.Tags).MaxItems(2).MaxItems(5);
        });
        Assert.Equal(3, properties["name"]!["minLength"]!.GetValue<int>());
        Assert.Equal(8, properties["name"]!["maxLength"]!.GetValue<int>());
        Assert.Equal(8, properties["code"]!["maxLength"]!.GetValue<int>());
        Assert.Equal(0, properties["notes"]!["maxLength"]!.GetValue<int>());
        Assert.Equal(2, properties["tags"]!["maxItems"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NumericBoundsIntersectRegardlessOfRuleOrder(bool rangeFirst)
    {
        var properties = await WidgetPropertiesAsync(validator =>
        {
            var quantity = validator.RuleFor(widget => widget.Quantity);
            if (rangeFirst)
                quantity.InclusiveBetween(-4, 8).ExclusiveBetween(-5, 9);
            quantity.GreaterThanOrEqualTo(-10).LessThanOrEqualTo(6).GreaterThan(-7).LessThan(7);
            if (!rangeFirst)
                quantity.InclusiveBetween(-4, 8).ExclusiveBetween(-5, 9);
        });
        var quantity = properties["quantity"]!;
        Assert.Equal(-4, quantity["minimum"]!.GetValue<int>());
        Assert.Equal(6, quantity["maximum"]!.GetValue<int>());
        Assert.Null(quantity["exclusiveMinimum"]);
        Assert.Null(quantity["exclusiveMaximum"]);
    }

    [Fact]
    public async Task StrictComparisonsWinTiesAndDatesStayStrings()
    {
        var properties = await WidgetPropertiesAsync(validator =>
        {
            validator.RuleFor(widget => widget.Quantity).GreaterThan(0).InclusiveBetween(0, 10).LessThan(10);
            validator.RuleFor(widget => widget.AvailableOn).GreaterThan(new DateOnly(2030, 1, 1));
        });
        Assert.Equal(0, properties["quantity"]!["exclusiveMinimum"]!.GetValue<int>());
        Assert.Equal(10, properties["quantity"]!["exclusiveMaximum"]!.GetValue<int>());
        Assert.Null(properties["available_on"]!["exclusiveMinimum"]);
    }

    private static async Task<JsonNode> WidgetPropertiesAsync(Action<InlineValidator<CreateWidget>> configure)
    {
        var app = TestApi.Create(Widgets.Setup(services: services =>
        {
            var validator = new InlineValidator<CreateWidget>();
            configure(validator);
            services.AddSingleton<IValidator<CreateWidget>>(validator);
        }));
        await using var lifetime = app.ConfigureAwait(true);
        var contract = await Contract.GenerateAsync(app.Services, TestApi.Cancellation).ConfigureAwait(true);
        return contract["components"]!["schemas"]!["CreateWidget"]!["properties"]!;
    }

    [Fact]
    public async Task ListEndpointsDeclareTheirPageSizeCap()
    {
        await using var app = TestApi.Create();
        var contract = await Contract.GenerateAsync(app.Services, TestApi.Cancellation);
        var parameters = ContractSchema.Parameters(contract["paths"]!["/v1/test-widgets"]!["get"]);
        Assert.Equal(PageQuery.MaxPerPage, parameters["query per_page"]["schema"]!["maximum"]!.GetValue<int>());
        Assert.Equal(PageQuery.MaxCursorLength, parameters["query cursor"]["schema"]!["maxLength"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("POST /v1/test-widgets")]
    [InlineData("PATCH /v1/test-widgets/{widget}")]
    [InlineData("POST /v1/test-charges")]
    public async Task GeneratedNegativeCasesAreRejected(string location)
    {
        ArgumentNullException.ThrowIfNull(location);
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        var widget = app.Service<WidgetStore>().Add("Seed", 1);
        var contract = await Contract.GenerateAsync(app.Services, TestApi.Cancellation);
        var cases = new ContractCases(contract, Samples).For(location).ToList();
        Assert.Contains(cases, item => item.Name.StartsWith("missing", StringComparison.Ordinal) || location.StartsWith("PATCH", StringComparison.Ordinal));
        Assert.Contains(cases, item => item.Name.StartsWith("oversized", StringComparison.Ordinal));
        foreach (var item in cases)
        {
            var path = item.Path.Replace("{widget}", widget.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            using var response = await api.SendJsonAsync(new HttpMethod(item.Method), path, item.Body.ToJsonString(), Guid.NewGuid().ToString());
            var body = await response.Content.ReadAsStringAsync(TestApi.Cancellation);
            if (item.Field is null)
            {
                Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.BadGateway, item.Name + ": " + body);
                continue;
            }

            Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, item.Name + ": " + body);
            Assert.True(ErrorTests.Errors(JsonNode.Parse(body)!.AsObject()).ContainsKey(item.Field), item.Name + ": " + body);
        }
    }

    [Fact]
    public async Task EachPatchBuildPublishesItsOwnImmutableContract()
    {
        await using var older = TestApi.Create(Widgets.Setup(options => options.BuildVersion = "1.4.1"));
        await using var newer = TestApi.Create(Widgets.Setup(options => options.BuildVersion = "1.4.2"));
        using var olderApi = await older.StartClientAsync();
        using var newerApi = await newer.StartClientAsync();
        foreach (var (api, version) in new[] { (olderApi, "1.4.1"), (newerApi, "1.4.2") })
        {
            using var health = await api.GetPathAsync("/health");
            using var document = await api.GetPathAsync(TestRoutes.Document);
            using var again = await api.GetPathAsync(TestRoutes.Document);
            var published = await TestApi.ReadAsync(document);
            Assert.Equal(version, (await TestApi.ReadAsync(health))["version"]?.GetValue<string>());
            Assert.Equal(version, document.Headers.GetValues("Larasharp-Version").Single());
            Assert.Equal(version, published["info"]?[Contract.BuildVersionExtension]?.GetValue<string>());
            Assert.Equal(TestRoutes.Settings.Version, published["info"]?["version"]?.GetValue<string>());
            Assert.NotNull(published["paths"]?["/v1/test-widgets"]);
            Assert.Equal(published.ToJsonString(), (await TestApi.ReadAsync(again)).ToJsonString());
        }
    }

    [Fact]
    public async Task TheContractCommandWritesAndChecksTheSnapshot()
    {
        var folder = Directory.CreateTempSubdirectory("contract command ");
        try
        {
            var snapshot = Path.Combine(folder.FullName, "openapi.json");
            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(0, await ContractCommand.RunAsync(Application.Configure(), [ContractCommand.Generate, snapshot], output, error, TestApi.Cancellation));
            Assert.Equal(0, await ContractCommand.RunAsync(Application.Configure(), [ContractCommand.Check, "--snapshot", snapshot, "--released", snapshot], output, error, TestApi.Cancellation));
            await File.WriteAllTextAsync(snapshot, "{}", TestApi.Cancellation);
            Assert.Equal(1, await ContractCommand.RunAsync(Application.Configure(), [ContractCommand.Check, "--snapshot", snapshot], output, error, TestApi.Cancellation));
            Assert.Equal(1, await ContractCommand.RunAsync(Application.Configure(), ["contract:unknown"], output, error, TestApi.Cancellation));
            Assert.Equal(1, await ContractCommand.RunAsync(Application.Configure(), [ContractCommand.Check, "--unknown", snapshot], output, error, TestApi.Cancellation));
            Assert.Equal(1, await ContractCommand.RunAsync(Application.Configure(), [ContractCommand.Check, "--snapshot"], output, error, TestApi.Cancellation));
            Assert.Equal(1, await ContractCommand.RunAsync(Application.Configure(), [ContractCommand.Check, "--snapshot", Path.Combine(folder.FullName, "missing.json")], output, error, TestApi.Cancellation));
            Assert.Contains("does not match the routes", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("Wrote", output.ToString(), StringComparison.Ordinal);

            var nonObject = Path.Combine(folder.FullName, "array.json");
            await File.WriteAllTextAsync(nonObject, "[]", TestApi.Cancellation);
            Assert.Throws<InvalidDataException>(() => Contract.Read(nonObject));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task UnwrapsPatchFieldsInsideCollectionsAndDictionaries()
    {
        await using var app = TestApi.Create(NestedPatchController.Setup());
        var contract = await Contract.GenerateAsync(app.Services, TestApi.Cancellation);
        var patchList = contract["components"]!["schemas"]!["PatchListOrderPatch"]!["properties"]!;
        Assert.Equal("string", patchList["tags"]!["items"]!["type"]?.GetValue<string>());
        Assert.Equal("string", patchList["codes"]!["items"]!["type"]?.GetValue<string>());
        Assert.Equal("string", patchList["metadata"]!["additionalProperties"]!["type"]?.GetValue<string>());
        var linesItems = ContractSchema.View(contract, patchList["lines"]!["items"]);
        Assert.NotNull(linesItems);
        Assert.Contains("object", linesItems.Types);
        Assert.NotNull(linesItems.Properties?["city"]);

        var bounds = ContractBounds.Check(contract);
        Assert.Contains(bounds, issue => issue.Location.Contains("nested-patch-list-orders", StringComparison.Ordinal)
            && issue.Location.Contains("tags[]", StringComparison.Ordinal));
        Assert.Contains(bounds, issue => issue.Location.Contains("nested-map-orders", StringComparison.Ordinal)
            && issue.Location.Contains("addresses.*", StringComparison.Ordinal));
    }
}
