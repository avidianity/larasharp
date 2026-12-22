using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Pagination;
using Larasharp.Tests.Support.Http;
using System.Globalization;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.OpenApi;

public sealed class ContractHardeningTests
{
    [Fact]
    public async Task OffsetPageQueryContractIncludesUpperBoundAndPassesBoundsCheck()
    {
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = TestRoutes.Controllers(typeof(OffsetItemsController)),
        });
        var contract = await Contract.GenerateAsync(app.Services, TestApi.Cancellation);
        var parameters = ContractSchema.Parameters(contract["paths"]!["/v1/test-offset-items"]!["get"]);
        var pageSchema = parameters["query " + OffsetPageQuery.PageField]["schema"]!;
        Assert.Equal(1, pageSchema["minimum"]!.GetValue<int>());
        Assert.Equal(int.MaxValue, pageSchema["maximum"]!.GetValue<int>());
        Assert.Empty(ContractBounds.Check(contract));
    }

    [Fact]
    public void DetectsAllOfPatternsAndMultipleOfTighteningAndWidening()
    {
        var baseDoc = SingleInputSchema("""{"type":"string","maxLength":50,"pattern":"^[A-Z]+$"}""");
        var withExtraPattern = SingleInputSchema("""{"type":"string","maxLength":50,"pattern":"^[A-Z]+$","allOf":[{"pattern":"^A.*$"}]}""");

        Assert.Contains(
            new ContractIssue("POST /items body", ContractIssueKinds.Tightened),
            ContractComparison.Compare(baseDoc, withExtraPattern));
        Assert.Empty(ContractComparison.Compare(withExtraPattern, baseDoc));

        var unboundedAllOf = SingleInputSchema("""{"allOf":[{"type":"object","properties":{"note":{"type":"string"}}}]}""");
        Assert.Contains(
            new ContractIssue("POST /items body.note", ContractIssueKinds.Unbounded),
            ContractBounds.Check(unboundedAllOf));

        var noStep = SingleInputSchema("""{"type":"number","minimum":0,"maximum":100}""");
        var stepSix = SingleInputSchema("""{"type":"number","minimum":0,"maximum":100,"multipleOf":6}""");
        var stepTwo = SingleInputSchema("""{"type":"number","minimum":0,"maximum":100,"multipleOf":2}""");
        var stepFour = SingleInputSchema("""{"type":"number","minimum":0,"maximum":100,"multipleOf":4}""");
        var badStep = SingleInputSchema("""{"type":"number","minimum":0,"maximum":100,"multipleOf":0}""");

        Assert.Contains(new ContractIssue("POST /items body", ContractIssueKinds.Tightened), ContractComparison.Compare(noStep, stepTwo));
        Assert.Empty(ContractComparison.Compare(stepSix, stepTwo));
        Assert.Empty(ContractComparison.Compare(stepSix, noStep));
        Assert.Contains(new ContractIssue("POST /items body", ContractIssueKinds.Tightened), ContractComparison.Compare(stepTwo, stepFour));
        Assert.Contains(new ContractIssue("POST /items body", ContractIssueKinds.Tightened), ContractComparison.Compare(stepSix, badStep));

        var hugeSix = SingleInputSchema("""{"type":"number","minimum":0,"maximum":1e32,"multipleOf":6e29}""");
        var hugeTwo = SingleInputSchema("""{"type":"number","minimum":0,"maximum":1e32,"multipleOf":2e29}""");
        var hugeFour = SingleInputSchema("""{"type":"number","minimum":0,"maximum":1e32,"multipleOf":4e29}""");
        Assert.Empty(ContractComparison.Compare(hugeSix, hugeTwo));
        Assert.Contains(new ContractIssue("POST /items body", ContractIssueKinds.Tightened), ContractComparison.Compare(hugeTwo, hugeFour));
    }

    [Fact]
    public void BoundsCheckCoversNonJsonBodiesBinaryUploadsAndHeaderCookieParameters()
    {
        var document = JsonNode.Parse("""
            {
              "paths": {
                "/upload": {
                  "post": {
                    "parameters": [
                      {"name": "X-Trace", "in": "header", "schema": {"type": "string"}},
                      {"name": "session", "in": "cookie", "schema": {"type": "string"}}
                    ],
                    "requestBody": {
                      "content": {
                        "multipart/form-data": {
                          "schema": {
                            "type": "object",
                            "properties": {
                              "file": {"type": "string", "format": "binary"},
                              "label": {"type": "string"}
                            }
                          }
                        },
                        "text/toon": {
                          "schema": {"type": "string"}
                        }
                      }
                    }
                  }
                }
              }
            }
            """)!.AsObject();

        var issues = ContractBounds.Check(document);
        Assert.Contains(new ContractIssue("POST /upload header X-Trace", ContractIssueKinds.Unbounded), issues);
        Assert.Contains(new ContractIssue("POST /upload cookie session", ContractIssueKinds.Unbounded), issues);
        Assert.Contains(new ContractIssue("POST /upload body multipart/form-data.label", ContractIssueKinds.Unbounded), issues);
        Assert.Contains(new ContractIssue("POST /upload body text/toon", ContractIssueKinds.Unbounded), issues);
        Assert.DoesNotContain(issues, issue => issue.Location.EndsWith(".file", StringComparison.Ordinal));
    }

    [Fact]
    public void ResolvesPathLevelParametersAndComponentReferences()
    {
        var released = JsonNode.Parse("""
            {
              "components": {
                "parameters": {
                  "TenantHeader": {"name": "X-Tenant", "in": "header", "required": true, "schema": {"type": "string", "maxLength": 40}},
                  "CycleA": {"$ref": "#/components/parameters/CycleB"},
                  "CycleB": {"$ref": "#/components/parameters/CycleA"}
                },
                "requestBodies": {
                  "NoteBody": {"required": true, "content": {"application/json": {"schema": {"type": "object", "properties": {"text": {"type": "string", "maxLength": 100}}}}}}
                },
                "responses": {
                  "OkNote": {"description": "OK", "content": {"application/json": {"schema": {"type": "object", "required": ["id"], "properties": {"id": {"type": "string"}}}}}}
                }
              },
              "paths": {
                "/notes": {
                  "parameters": [
                    {"$ref": "#/components/parameters/TenantHeader"},
                    {"$ref": "#/components/parameters/CycleA"}
                  ],
                  "post": {
                    "requestBody": {"$ref": "#/components/requestBodies/NoteBody"},
                    "responses": {"200": {"$ref": "#/components/responses/OkNote"}}
                  }
                }
              }
            }
            """)!.AsObject();

        Assert.Empty(ContractBounds.Check(released));
        Assert.Empty(ContractComparison.Compare(released, released.DeepClone().AsObject()));

        var broken = released.DeepClone().AsObject();
        broken["components"]!["parameters"]!["TenantHeader"]!["schema"]!["maxLength"] = 10;
        broken["components"]!["requestBodies"]!["NoteBody"]!["content"]!["application/json"]!["schema"]!["properties"]!["text"]!["maxLength"] = 50;
        broken["components"]!["responses"]!["OkNote"]!["content"]!["application/json"]!["schema"]!["required"] = new JsonArray();

        var issues = ContractComparison.Compare(released, broken);
        Assert.Contains(new ContractIssue("POST /notes header X-Tenant", ContractIssueKinds.Tightened), issues);
        Assert.Contains(new ContractIssue("POST /notes body.text", ContractIssueKinds.Tightened), issues);
        Assert.Contains(new ContractIssue("POST /notes response 200.id", ContractIssueKinds.NoLongerReturned), issues);
    }

    [Fact]
    public async Task ContractConsoleHandlesEqualsOptionsAndMalformedOrMissingFilesCleanly()
    {
        var folder = Directory.CreateTempSubdirectory("larasharp-openapi-cli-");
        try
        {
            var snapshot = Path.Combine(folder.FullName, "openapi.json");
            var corrupt = Path.Combine(folder.FullName, "corrupt.json");
            var missing = Path.Combine(folder.FullName, "missing.json");
            await File.WriteAllTextAsync(corrupt, "{not-valid-json", TestApi.Cancellation);

            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);

            Assert.Equal(0, await ContractCommand.RunAsync(Application.Configure(), [ContractCommand.Generate, snapshot], output, error, TestApi.Cancellation));
            Assert.Equal(0, await ContractCommand.RunAsync(Application.Configure(), [ContractCommand.Check, $"--snapshot={snapshot}", $"--released={snapshot}"], output, error, TestApi.Cancellation));

            Assert.Equal(1, await ContractCommand.RunAsync(Application.Configure(), [ContractCommand.Check, "--snapshot="], output, error, TestApi.Cancellation));
            Assert.Equal(1, await ContractCommand.RunAsync(Application.Configure(), [ContractCommand.Check, $"--snapshot={snapshot}", $"--snapshot={snapshot}"], output, error, TestApi.Cancellation));

            error.GetStringBuilder().Clear();
            Assert.Equal(1, await ContractCommand.RunAsync(Application.Configure(), [ContractCommand.Check, $"--snapshot={corrupt}"], output, error, TestApi.Cancellation));
            Assert.NotEmpty(error.ToString());

            error.GetStringBuilder().Clear();
            Assert.Equal(1, await ContractCommand.RunAsync(Application.Configure(), [ContractCommand.Check, $"--snapshot={snapshot}", $"--released={missing}"], output, error, TestApi.Cancellation));
            Assert.NotEmpty(error.ToString());

            error.GetStringBuilder().Clear();
            Assert.Equal(1, await ContractCommand.RunAsync(Application.Configure(), [ContractCommand.Check, $"--snapshot={snapshot}", $"--released={corrupt}"], output, error, TestApi.Cancellation));
            Assert.NotEmpty(error.ToString());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PublishCreatesMissingInfoAndSupportsExplicitDocumentName()
    {
        var stamped = Contract.Publish(new JsonObject(), "9.9.9");
        Assert.Equal("9.9.9", stamped["info"]![Contract.BuildVersionExtension]!.GetValue<string>());

        var settings = new OpenApiSettings("partners", "2027-04")
        {
            Title = "Partner API",
            RegisterInHttpHost = true,
        };
        await using var app = Application.Configure().CreateWeb([], new ApplicationBuilderOptions
        {
            OpenApi = settings,
            Services = TestRoutes.Controllers(typeof(OffsetItemsController)),
        });
        var json = await PublishedContract.PublishAsync(app.Services, "partners", TestApi.Cancellation);
        var parsed = JsonNode.Parse(json)!.AsObject();
        Assert.Equal("Partner API", parsed["info"]!["title"]!.GetValue<string>());
        Assert.Equal("2027-04", parsed["info"]!["version"]!.GetValue<string>());
        Assert.NotNull(parsed["info"]![Contract.BuildVersionExtension]);
    }

    private static JsonObject SingleInputSchema(string schemaJson) => JsonNode.Parse($$"""
        {
          "paths": {
            "/items": {
              "post": {
                "requestBody": {
                  "required": true,
                  "content": {
                    "application/json": {
                      "schema": {{schemaJson}}
                    }
                  }
                }
              }
            }
          }
        }
        """)!.AsObject();
}
