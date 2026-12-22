using FluentValidation;
using Larasharp.Framework.OpenApi;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Xunit;

namespace Larasharp.Tests.Unit.OpenApi;

public sealed class ContractAuditTests
{
    [Fact]
    public void OneSidedRecursiveRefsDoNotStackOverflowDuringComparison()
    {
        var recursiveDoc = JsonNode.Parse("""
            {
              "components": {
                "schemas": {
                  "Node": {
                    "type": "object",
                    "properties": {
                      "child": { "$ref": "#/components/schemas/Node" }
                    }
                  }
                }
              },
              "paths": {
                "/tree": {
                  "post": {
                    "requestBody": {
                      "content": {
                        "application/json": {
                          "schema": { "$ref": "#/components/schemas/Node" }
                        }
                      }
                    }
                  }
                }
              }
            }
            """)!.AsObject();

        var inlineDoc = JsonNode.Parse("""
            {
              "paths": {
                "/tree": {
                  "post": {
                    "requestBody": {
                      "content": {
                        "application/json": {
                          "schema": {
                            "type": "object",
                            "properties": {
                              "child": {
                                "type": "object",
                                "properties": {
                                  "child": { "type": "object" }
                                }
                              }
                            }
                          }
                        }
                      }
                    }
                  }
                }
              }
            }
            """)!.AsObject();

        // Neither direction hits StackOverflowException.
        _ = ContractComparison.Compare(inlineDoc, recursiveDoc);
        _ = ContractComparison.Compare(recursiveDoc, inlineDoc);
    }

    [Fact]
    public void BoundsAndComparisonTraverseAnyOfAndOneOfBranches()
    {
        var unboundedAnyOf = SinglePostBody("""
            {
              "anyOf": [
                { "type": "string", "maxLength": 20 },
                { "type": "string" },
                { "type": "null" }
              ]
            }
            """);
        Assert.Contains(new ContractIssue("POST /items body", ContractIssueKinds.Unbounded), ContractBounds.Check(unboundedAnyOf));

        var unboundedOneOf = SinglePostBody("""
            {
              "oneOf": [
                { "type": "integer", "minimum": 0, "maximum": 10 },
                { "type": "number", "minimum": 0 }
              ]
            }
            """);
        Assert.Contains(new ContractIssue("POST /items body", ContractIssueKinds.Unbounded), ContractBounds.Check(unboundedOneOf));

        var releasedInput = SinglePostBody("""
            {
              "anyOf": [
                { "type": "string", "maxLength": 50 },
                { "type": "integer", "minimum": 0, "maximum": 10 }
              ]
            }
            """);
        var widenedInput = SinglePostBody("""
            {
              "anyOf": [
                { "type": "string", "maxLength": 50 },
                { "type": "integer", "minimum": 0, "maximum": 10 },
                { "type": "boolean" }
              ]
            }
            """);
        var tightenedInput = SinglePostBody("""
            {
              "anyOf": [
                { "type": "string", "maxLength": 10 },
                { "type": "integer", "minimum": 0, "maximum": 10 }
              ]
            }
            """);
        var removedBranchInput = SinglePostBody("""
            {
              "anyOf": [
                { "type": "string", "maxLength": 50 }
              ]
            }
            """);

        Assert.Empty(ContractComparison.Compare(releasedInput, widenedInput));
        Assert.Contains(new ContractIssue("POST /items body", ContractIssueKinds.Tightened), ContractComparison.Compare(releasedInput, tightenedInput));
        Assert.NotEmpty(ContractComparison.Compare(releasedInput, removedBranchInput));

        // Response oneOf adding an unexpected variant is breaking; narrowing is compatible.
        var releasedResponse = SingleGetResponse("""
            {
              "oneOf": [
                { "type": "string" },
                { "type": "integer" }
              ]
            }
            """);
        var expandedResponse = SingleGetResponse("""
            {
              "oneOf": [
                { "type": "string" },
                { "type": "integer" },
                { "type": "boolean" }
              ]
            }
            """);
        var narrowedResponse = SingleGetResponse("""
            {
              "oneOf": [
                { "type": "string" }
              ]
            }
            """);

        Assert.Contains(new ContractIssue("GET /items response 200", ContractIssueKinds.TypeChanged), ContractComparison.Compare(releasedResponse, expandedResponse));
        Assert.Empty(ContractComparison.Compare(releasedResponse, narrowedResponse));
    }

    [Fact]
    public void UnescapesJsonPointerRefTokensInSchemasAndComponents()
    {
        Assert.Equal("Foo/Bar~Baz", ContractSchema.ReferenceName("#/components/schemas/Foo~1Bar~0Baz"));
        Assert.Equal("A~1B", ContractSchema.ReferenceName("#/components/schemas/A~01B"));
        Assert.Equal("My Type", ContractSchema.ReferenceName("#/components/schemas/My%20Type"));

        var doc = JsonNode.Parse("""
            {
              "components": {
                "schemas": {
                  "Org/User~1": { "type": "string" }
                },
                "requestBodies": {
                  "Payload/V1~0": {
                    "content": {
                      "application/json": {
                        "schema": { "$ref": "#/components/schemas/Org~1User~01" }
                      }
                    }
                  }
                }
              },
              "paths": {
                "/users": {
                  "post": {
                    "requestBody": { "$ref": "#/components/requestBodies/Payload~1V1~00" }
                  }
                }
              }
            }
            """)!.AsObject();

        var issues = ContractBounds.Check(doc);
        Assert.Contains(new ContractIssue("POST /users body", ContractIssueKinds.Unbounded), issues);
    }

    [Fact]
    public async Task ValidationSchemaTransformerEnforcesBoundsOnNullableAnyOfAndSchemaReferencesWithoutMutatingSharedTarget()
    {
        var sharedString = new OpenApiSchema { Type = JsonSchemaType.String };
        var document = new OpenApiDocument
        {
            Components = new OpenApiComponents
            {
                Schemas = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
                {
                    ["SharedString"] = sharedString,
                },
            },
        };
        document.RegisterComponents();

        var rootSchema = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Properties = new Dictionary<string, IOpenApiSchema>(StringComparer.Ordinal)
            {
                ["nullable_any_of"] = new OpenApiSchema
                {
                    AnyOf = [new OpenApiSchema { Type = JsonSchemaType.String }, new OpenApiSchema { Type = JsonSchemaType.Null }],
                },
                ["ref_prop"] = new OpenApiSchemaReference("SharedString", document),
                ["nullable_ref"] = new OpenApiSchema
                {
                    AnyOf = [new OpenApiSchemaReference("SharedString", document), new OpenApiSchema { Type = JsonSchemaType.Null }],
                },
                ["nullable_list"] = new OpenApiSchema
                {
                    AnyOf =
                    [
                        new OpenApiSchema
                        {
                            Type = JsonSchemaType.Array,
                            Items = new OpenApiSchema
                            {
                                AnyOf = [new OpenApiSchema { Type = JsonSchemaType.String }, new OpenApiSchema { Type = JsonSchemaType.Null }],
                            },
                        },
                        new OpenApiSchema { Type = JsonSchemaType.Null },
                    ],
                },
            },
        };

        var validator = new InlineValidator<TransformTarget>();
        validator.RuleFor(x => x.NullableAnyOf).MaximumLength(25).OverridePropertyName("nullable_any_of");
        validator.RuleFor(x => x.RefProp).MaximumLength(30).OverridePropertyName("ref_prop");
        validator.RuleFor(x => x.NullableRef).MaximumLength(35).OverridePropertyName("nullable_ref");
        validator.RuleForEach(x => x.NullableList).MaximumLength(15).OverridePropertyName("nullable_list");

        var services = new ServiceCollection()
            .AddSingleton<IValidator<TransformTarget>>(validator)
            .BuildServiceProvider();
        await using var spLifetime = services.ConfigureAwait(false);

        var transformer = new ValidationSchemaTransformer();
        var context = new OpenApiSchemaTransformerContext
        {
            DocumentName = "v1",
            JsonTypeInfo = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            }.GetTypeInfo<TransformTarget>(),
            JsonPropertyInfo = null,
            ParameterDescription = null,
            ApplicationServices = services,
        };

        await transformer.TransformAsync(rootSchema, context, TestContext.Current.CancellationToken);

        var anyOfInner = Assert.IsType<OpenApiSchema>(((OpenApiSchema)rootSchema.Properties["nullable_any_of"]).AnyOf![0]);
        Assert.Equal(25, anyOfInner.MaxLength);

        var refReplaced = Assert.IsType<OpenApiSchema>(rootSchema.Properties["ref_prop"]);
        Assert.Equal(30, refReplaced.MaxLength);

        var nullableRefInner = Assert.IsType<OpenApiSchema>(((OpenApiSchema)rootSchema.Properties["nullable_ref"]).AnyOf![0]);
        Assert.Equal(35, nullableRefInner.MaxLength);

        var listBranch = Assert.IsType<OpenApiSchema>(((OpenApiSchema)rootSchema.Properties["nullable_list"]).AnyOf![0]);
        var listItemBranch = Assert.IsType<OpenApiSchema>(((OpenApiSchema)listBranch.Items!).AnyOf![0]);
        Assert.Equal(15, listItemBranch.MaxLength);

        // Shared component schema must remain untouched.
        Assert.Null(sharedString.MaxLength);
        Assert.Equal("v", new TransformTarget("a", "v", null, null).RefProp);
    }

    private sealed record TransformTarget(string? NullableAnyOf, string RefProp, string? NullableRef, List<string?>? NullableList);

    private static JsonObject SinglePostBody(string schemaJson) => JsonNode.Parse($$"""
        {
          "paths": {
            "/items": {
              "post": {
                "requestBody": {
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

    private static JsonObject SingleGetResponse(string schemaJson) => JsonNode.Parse($$"""
        {
          "paths": {
            "/items": {
              "get": {
                "responses": {
                  "200": {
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
        }
        """)!.AsObject();
}
