using Larasharp.Framework.OpenApi;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.OpenApi;

public sealed class SchemaShapeTests
{
    [Fact]
    public void CanonicalOrderingPreservesNullValuesAndArrayPositions()
    {
        var node = JsonNode.Parse("""
            {"tags":[{"name":"z"},{}],"required":["b",null,"a"],"default":null,"enum":["z",null,"a"]}
            """);
        Assert.Equal("""
            {"default":null,"enum":["z",null,"a"],"required":[null,"a","b"],"tags":[{},{"name":"z"}]}
            """, Contract.Canonical(node!).ToJsonString());
    }

    [Theory]
    [InlineData("anyOf")]
    [InlineData("oneOf")]
    public void NullableWrapperRetainsBoundsAndBothTypes(string keyword)
    {
        var schema = ViewUnion(keyword, """[{"type":"null"},{"type":"string","maxLength":8}]""");
        Assert.Contains("null", schema.Types);
        Assert.Contains("string", schema.Types);
        Assert.Equal(8, schema.Number("maxLength"));
    }

    [Theory]
    [InlineData("anyOf")]
    [InlineData("oneOf")]
    public void SingleElementNonNullUnionDoesNotAddNullType(string keyword)
    {
        var schema = ViewUnion(keyword, """[{"type":"string"}]""");
        Assert.DoesNotContain("null", schema.Types);
    }

    [Theory]
    [InlineData("""[{"type":"string"},{"type":"integer"}]""")]
    [InlineData("""[{"type":"null"},null]""")]
    [InlineData("""[{"type":"null"},{"$ref":"#/components/schemas/Absent"},{}]""")]
    public void AmbiguousOrIncompleteUnionStaysIntact(string members)
    {
        var node = new JsonObject { ["oneOf"] = JsonNode.Parse(members) };
        var schema = Assert.IsType<ContractSchema>(ContractSchema.View([], node));
        Assert.Same(node, schema.Value);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"components":{}}""")]
    [InlineData("""{"components":{"schemas":{}}}""")]
    public void UnresolvedReferencesKeepTheirNameWithoutInventingConstraints(string document)
    {
        var reference = JsonNode.Parse("""{"$ref":"#/components/schemas/Missing"}""");
        var schema = Assert.IsType<ContractSchema>(ContractSchema.View(JsonNode.Parse(document)!.AsObject(), reference));
        Assert.Equal("Missing", schema.Reference);
        Assert.Empty(schema.Types);
    }

    [Fact]
    public void NumericBoundsRequireBothEndsAndIgnoreInvalidValues()
    {
        var document = JsonNode.Parse("""
            {"paths":{"/items":{"get":{"parameters":[
              {"name":"price","in":"query","schema":{"type":"number","minimum":0,"maximum":"unknown"}},
              {"name":"weight","in":"query","schema":{"type":"number","exclusiveMinimum":0,"exclusiveMaximum":50}}
            ]}}}}
            """);
        var issue = Assert.Single(ContractBounds.Check(document!.AsObject()));
        Assert.Equal(new ContractIssue("GET /items query price", ContractIssueKinds.Unbounded), issue);
    }

    [Fact]
    public void MissingPathsAndEmptyPathEntriesExposeNoOperations()
    {
        Assert.Empty(ContractSchema.Operations([]));
        Assert.Empty(ContractSchema.Operations(new JsonObject { ["paths"] = new JsonObject { ["/items"] = null } }));
    }

    [Fact]
    public void SharedReferenceIsCheckedInBothBodyAndLaterQueryParameter()
    {
        var document = JsonNode.Parse("""
            {
              "components": {"schemas": {"Shared": {"type": "string"}}},
              "paths": {
                "/first": {"post": {"requestBody": {"content": {"application/json": {"schema": {"$ref": "#/components/schemas/Shared"}}}}}},
                "/second": {"get": {"parameters": [{"name": "filter", "in": "query", "schema": {"$ref": "#/components/schemas/Shared"}}]}}
              }
            }
            """);
        var issues = ContractBounds.Check(document!.AsObject());
        Assert.Contains(new ContractIssue("POST /first body", ContractIssueKinds.Unbounded), issues);
        Assert.Contains(new ContractIssue("GET /second query filter", ContractIssueKinds.Unbounded), issues);
    }

    [Fact]
    public void SharedReferenceInputNullabilityTighteningOnSecondPropertyIsDetected()
    {
        var released = JsonNode.Parse("""
            {
              "components": {"schemas": {"Address": {"type": "object", "properties": {"city": {"type": "string"}}}}},
              "paths": {
                "/orders": {
                  "post": {
                    "requestBody": {
                      "content": {
                        "application/json": {
                          "schema": {
                            "type": "object",
                            "properties": {
                              "billing_address": {"$ref": "#/components/schemas/Address"},
                              "shipping_address": {"anyOf": [{"$ref": "#/components/schemas/Address"}, {"type": "null"}]}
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
        var current = JsonNode.Parse("""
            {
              "components": {"schemas": {"Address": {"type": "object", "properties": {"city": {"type": "string"}}}}},
              "paths": {
                "/orders": {
                  "post": {
                    "requestBody": {
                      "content": {
                        "application/json": {
                          "schema": {
                            "type": "object",
                            "properties": {
                              "billing_address": {"$ref": "#/components/schemas/Address"},
                              "shipping_address": {"$ref": "#/components/schemas/Address"}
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

        var issues = ContractComparison.Compare(released, current);
        Assert.Contains(new ContractIssue("POST /orders body.shipping_address", ContractIssueKinds.TypeChanged), issues);
    }

    [Fact]
    public void SharedReferenceOutputNullabilityWideningOnSecondPropertyIsDetected()
    {
        var released = JsonNode.Parse("""
            {
              "components": {"schemas": {"Address": {"type": "object", "properties": {"city": {"type": "string"}}}}},
              "paths": {
                "/orders": {
                  "get": {
                    "responses": {
                      "200": {
                        "content": {
                          "application/json": {
                            "schema": {
                              "type": "object",
                              "properties": {
                                "billing_address": {"$ref": "#/components/schemas/Address"},
                                "shipping_address": {"$ref": "#/components/schemas/Address"}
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
        var current = JsonNode.Parse("""
            {
              "components": {"schemas": {"Address": {"type": "object", "properties": {"city": {"type": "string"}}}}},
              "paths": {
                "/orders": {
                  "get": {
                    "responses": {
                      "200": {
                        "content": {
                          "application/json": {
                            "schema": {
                              "type": "object",
                              "properties": {
                                "billing_address": {"$ref": "#/components/schemas/Address"},
                                "shipping_address": {"anyOf": [{"$ref": "#/components/schemas/Address"}, {"type": "null"}]}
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

        var issues = ContractComparison.Compare(released, current);
        Assert.Contains(new ContractIssue("GET /orders response 200.shipping_address", ContractIssueKinds.TypeChanged), issues);
    }

    [Fact]
    public void CyclicReferenceComparisonTerminatesAndDetectsNullabilityChange()
    {
        var released = JsonNode.Parse("""
            {
              "components": {"schemas": {"Node": {"type": "object", "properties": {"next": {"$ref": "#/components/schemas/Node"}}}}},
              "paths": {
                "/nodes": {
                  "get": {
                    "responses": {
                      "200": {
                        "content": {
                          "application/json": {
                            "schema": {"$ref": "#/components/schemas/Node"}
                          }
                        }
                      }
                    }
                  }
                }
              }
            }
            """)!.AsObject();
        var widened = JsonNode.Parse("""
            {
              "components": {"schemas": {"Node": {"type": "object", "properties": {"next": {"anyOf": [{"$ref": "#/components/schemas/Node"}, {"type": "null"}]}}}}},
              "paths": {
                "/nodes": {
                  "get": {
                    "responses": {
                      "200": {
                        "content": {
                          "application/json": {
                            "schema": {"$ref": "#/components/schemas/Node"}
                          }
                        }
                      }
                    }
                  }
                }
              }
            }
            """)!.AsObject();

        Assert.Empty(ContractComparison.Compare(released, released));
        var issues = ContractComparison.Compare(released, widened);
        Assert.Contains(new ContractIssue("GET /nodes response 200.next", ContractIssueKinds.TypeChanged), issues);
    }

    [Fact]
    public void DictionaryAdditionalPropertiesAreCheckedForBoundsAndCompatibility()
    {
        var unbounded = JsonNode.Parse("""
            {
              "paths": {
                "/labels": {
                  "post": {
                    "requestBody": {
                      "content": {
                        "application/json": {
                          "schema": {
                            "type": "object",
                            "properties": {
                              "tags": {"type": "object", "additionalProperties": {"type": "string"}}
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
        Assert.Contains(new ContractIssue("POST /labels body.tags.*", ContractIssueKinds.Unbounded), ContractBounds.Check(unbounded));

        var tightened = JsonNode.Parse("""
            {
              "paths": {
                "/labels": {
                  "post": {
                    "requestBody": {
                      "content": {
                        "application/json": {
                          "schema": {
                            "type": "object",
                            "properties": {
                              "tags": {"type": "object", "additionalProperties": {"type": "integer"}}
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
        Assert.Contains(new ContractIssue("POST /labels body.tags.*", ContractIssueKinds.TypeChanged), ContractComparison.Compare(unbounded, tightened));
    }

    [Fact]
    public void ViewFollowsChainedRefsAndNullableUnionTargetsWithCycleGuard()
    {
        var document = JsonNode.Parse("""
            {
              "components": {
                "schemas": {
                  "Alias": {"$ref": "#/components/schemas/NullableName"},
                  "NullableName": {"anyOf": [{"$ref": "#/components/schemas/Name"}, {"type": "null"}]},
                  "Name": {"type": "string", "maxLength": 40},
                  "LoopA": {"$ref": "#/components/schemas/LoopB"},
                  "LoopB": {"$ref": "#/components/schemas/LoopA"}
                }
              }
            }
            """)!.AsObject();

        var resolved = Assert.IsType<ContractSchema>(ContractSchema.View(document, JsonNode.Parse("""{"$ref":"#/components/schemas/Alias"}""")));
        Assert.Contains("string", resolved.Types);
        Assert.Contains("null", resolved.Types);
        Assert.Equal(40, resolved.Number("maxLength"));

        var cyclic = Assert.IsType<ContractSchema>(ContractSchema.View(document, JsonNode.Parse("""{"$ref":"#/components/schemas/LoopA"}""")));
        Assert.NotNull(cyclic);
    }

    [Fact]
    public void ViewMergesOpenApi31SiblingsOverResolvedTarget()
    {
        var document = JsonNode.Parse("""
            {
              "components": {
                "schemas": {
                  "BaseText": {"type": "string", "maxLength": 100, "description": "base"}
                }
              }
            }
            """)!.AsObject();

        var node = JsonNode.Parse("""{"$ref":"#/components/schemas/BaseText","maxLength":25,"description":"override"}""");
        var resolved = Assert.IsType<ContractSchema>(ContractSchema.View(document, node));

        Assert.Contains("string", resolved.Types);
        Assert.Equal(25, resolved.Number("maxLength"));
        Assert.Equal("override", resolved.Text("description"));

        var typed = Assert.IsType<ContractSchema>(ContractSchema.View(document, JsonNode.Parse("""{"$ref":"#/components/schemas/BaseText","type":["string","null"]}""")));
        Assert.Contains("null", typed.Types);
    }

    [Fact]
    public void RepeatedReferenceSiblingsAreCheckedForBoundsAndCompatibility()
    {
        var unbounded = JsonNode.Parse("""
            {
              "components": {"schemas": {"Text": {"type": "string"}}},
              "paths": {
                "/notes": {
                  "post": {
                    "requestBody": {
                      "content": {
                        "application/json": {
                          "schema": {
                            "type": "object",
                            "properties": {
                              "first": {"$ref": "#/components/schemas/Text", "maxLength": 50},
                              "second": {"$ref": "#/components/schemas/Text"}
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
        Assert.Contains(new ContractIssue("POST /notes body.second", ContractIssueKinds.Unbounded), ContractBounds.Check(unbounded));

        var released = JsonNode.Parse("""
            {
              "components": {"schemas": {"Text": {"type": "string"}}},
              "paths": {
                "/notes": {
                  "post": {
                    "requestBody": {
                      "content": {
                        "application/json": {
                          "schema": {
                            "type": "object",
                            "properties": {
                              "first": {"$ref": "#/components/schemas/Text", "maxLength": 50},
                              "second": {"$ref": "#/components/schemas/Text", "maxLength": 50}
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
        var tightened = JsonNode.Parse("""
            {
              "components": {"schemas": {"Text": {"type": "string"}}},
              "paths": {
                "/notes": {
                  "post": {
                    "requestBody": {
                      "content": {
                        "application/json": {
                          "schema": {
                            "type": "object",
                            "properties": {
                              "first": {"$ref": "#/components/schemas/Text", "maxLength": 50},
                              "second": {"$ref": "#/components/schemas/Text", "maxLength": 20}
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
        Assert.Contains(new ContractIssue("POST /notes body.second", ContractIssueKinds.Tightened), ContractComparison.Compare(released, tightened));
    }

    private static ContractSchema ViewUnion(string keyword, string members) =>
        Assert.IsType<ContractSchema>(ContractSchema.View([], new JsonObject { [keyword] = JsonNode.Parse(members) }));
}
