using Larasharp.Framework.Mcp;
using Larasharp.Framework.Support;
using Larasharp.Framework.Validation;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Tests.Unit.Mcp;

/// <summary>Primitives that take and return ULIDs and typed IDs.</summary>
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Dependency injection and JSON create them.")]
internal static class McpIds
{
    internal sealed class Order;

    internal sealed record Input(
        [property: Description("The batch.")] Ulid Batch,
        Ulid? Parent,
        UlidId<Order> Order,
        UlidId<Order>? Previous,
        EntityId<Order> Entity,
        LegacyId<Order> Legacy,
        IReadOnlyList<Ulid> Lines,
        IReadOnlyList<UlidId<Order>> Related,
        IReadOnlyDictionary<string, Ulid?> Named);

    internal sealed record Output(
        Ulid Batch,
        Ulid? Parent,
        UlidId<Order> Order,
        UlidId<Order>? Previous,
        EntityId<Order> Entity,
        LegacyId<Order> Legacy,
        IReadOnlyList<Ulid> Lines,
        IReadOnlyList<UlidId<Order>> Related,
        IReadOnlyDictionary<string, Ulid?> Named);

    internal sealed record Arguments(Ulid Batch, UlidId<Order> Order, EntityId<Order> Entity, LegacyId<Order> Legacy);

    internal sealed class InputValidator : Validator<Input>
    {
        protected override void Rules(RuleBuilder<Input> rules) => rules
            .Field(input => input.Batch, "required")
            .Field(input => input.Order, "required")
            .Field(input => input.Legacy, "required");
    }

    internal sealed class ArgumentsValidator : Validator<Arguments>
    {
        protected override void Rules(RuleBuilder<Arguments> rules) => rules
            .Field(input => input.Batch, "required")
            .Field(input => input.Order, "required")
            .Field(input => input.Entity, "required")
            .Field(input => input.Legacy, "required");
    }

    [McpTool("ids", "Returns the IDs it gets.")]
    internal sealed class IdTool : McpStructuredTool<Input, Output>
    {
        protected override Task<McpStructuredResult<Output>> HandleAsync(Input input, McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<McpStructuredResult<Output>>(new Output(
                input.Batch, input.Parent, input.Order, input.Previous, input.Entity, input.Legacy, input.Lines, input.Related, input.Named));
    }

    [McpPrompt("ids", "Shows the IDs it gets.")]
    internal sealed class IdPrompt : McpPrompt<Arguments>
    {
        protected override Task<McpPromptResult> HandleAsync(Arguments input, McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(McpPromptResult.User($"{input.Batch} {input.Order} {input.Entity} {input.Legacy}"));
    }

    [McpResource("batches://{id}", "batch", "One batch.")]
    internal sealed class BatchResource : McpResource
    {
        protected internal override Task<McpContent?> ReadAsync(McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<McpContent?>(McpContent.Text($"batch {request.Variable<Ulid>("id")}"));
    }

    [McpResource("orders://{id}/{line}", "line", "One line of an order.")]
    internal sealed class LineResource : McpResource
    {
        protected internal override Task<McpContent?> ReadAsync(McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<McpContent?>(McpContent.Text(
                $"order {request.Variable<UlidId<Order>>("id")} line {request.Variable<LegacyId<Order>>("line")}"));
    }
}
