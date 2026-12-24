using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Larasharp.Framework.Mcp;
using Larasharp.Framework.Validation;

namespace Larasharp.Tests.Unit.Mcp;

/// <summary>Records whose JSON schema is easy to get wrong, with the primitives that use them.</summary>
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Dependency injection and JSON create them.")]
internal static class McpShapes
{
    internal sealed record AnyInput(
        JsonElement Filter,
        [property: Description("Anything.")] object? Extra,
        IReadOnlyDictionary<string, object>? Named,
        IReadOnlyList<JsonElement>? Listed);

    internal sealed record AnyOutput(JsonElement Value, object? Extra);

    internal sealed record Part(
        string Name,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Count,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Kept);

    internal sealed record IgnoringOutput(
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note, Part First, IReadOnlyList<Part> Others);

    internal sealed record GlobalOutput(string Name, string? Note);

    internal sealed record Address(string City, int Floor);

    internal sealed record StrictAddress
    {
        public required string City { get; init; }

        public int Floor { get; init; }
    }

    internal sealed record NestedInput(string Title, int Priority, Address? Home, StrictAddress? Billing, IReadOnlyList<Address>? Others);

    internal sealed record ListArguments(string Title, IReadOnlyList<string>? Tags);

    internal sealed record ObjectArguments(string Title, Address? Home);

    internal sealed record MapArguments(IReadOnlyDictionary<string, string> Labels);

    internal sealed class AnyInputValidator : Validator<AnyInput>
    {
        protected override void Rules(RuleBuilder<AnyInput> rules)
        {
        }
    }

    internal sealed class NestedInputValidator : Validator<NestedInput>
    {
        protected override void Rules(RuleBuilder<NestedInput> rules) => rules.Field(input => input.Title, "required");
    }

    internal sealed class ListArgumentsValidator : Validator<ListArguments>
    {
        protected override void Rules(RuleBuilder<ListArguments> rules) => rules.Field(input => input.Title, "required");
    }

    internal sealed class ObjectArgumentsValidator : Validator<ObjectArguments>
    {
        protected override void Rules(RuleBuilder<ObjectArguments> rules) => rules.Field(input => input.Title, "required");
    }

    internal sealed class MapArgumentsValidator : Validator<MapArguments>
    {
        protected override void Rules(RuleBuilder<MapArguments> rules) => rules.Field(input => input.Labels, "required");
    }

    [McpTool("any", "Takes and returns any JSON.")]
    internal sealed class AnyTool : McpStructuredTool<AnyInput, AnyOutput>
    {
        protected override Task<McpStructuredResult<AnyOutput>> HandleAsync(AnyInput input, McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<McpStructuredResult<AnyOutput>>(new AnyOutput(input.Filter, input.Extra));
    }

    [McpTool("ignoring", "Leaves out empty fields.")]
    internal sealed class IgnoringTool : McpStructuredTool<McpNoInput, IgnoringOutput>
    {
        protected override Task<McpStructuredResult<IgnoringOutput>> HandleAsync(
            McpNoInput input, McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<McpStructuredResult<IgnoringOutput>>(new IgnoringOutput(null, new Part("a", null, 0, null), [new Part("b", null, 0, null)]));
    }

    [McpTool("global", "Uses a context that leaves out empty fields.")]
    internal sealed class GlobalTool : McpStructuredTool<McpNoInput, GlobalOutput>
    {
        protected override Task<McpStructuredResult<GlobalOutput>> HandleAsync(
            McpNoInput input, McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<McpStructuredResult<GlobalOutput>>(new GlobalOutput("a", null));
    }

    [McpTool("nested", "Takes nested records.")]
    internal sealed class NestedTool : McpTool<NestedInput>
    {
        protected override Task<McpResult> HandleAsync(NestedInput input, McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(McpResult.Text($"priority {input.Priority}, city '{input.Home?.City}', floor {input.Home?.Floor}"));
    }

    internal abstract class Prompt<TInput> : McpPrompt<TInput>
        where TInput : class
    {
        protected override Task<McpPromptResult> HandleAsync(TInput input, McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(McpPromptResult.User("never"));
    }

    [McpPrompt("list", "Takes a list.")]
    internal sealed class ListPrompt : Prompt<ListArguments>;

    [McpPrompt("object", "Takes an object.")]
    internal sealed class ObjectPrompt : Prompt<ObjectArguments>;

    [McpPrompt("map", "Takes a map.")]
    internal sealed class MapPrompt : Prompt<MapArguments>;
}
