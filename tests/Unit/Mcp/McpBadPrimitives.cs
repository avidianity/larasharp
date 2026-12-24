using Larasharp.Framework.Mcp;
using Larasharp.Framework.Validation;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Tests.Unit.Mcp;

/// <summary>Primitives with one mistake each.</summary>
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Dependency injection creates them.")]
internal static class McpBadPrimitives
{
    internal sealed record Unlisted(string Name);

    internal sealed record Unvalidated(string Name);

    internal sealed record Patch(PatchField<string> Name);

    internal sealed record Tree(string Name, Tree? Child);

    internal abstract class Tool<TInput> : McpTool<TInput>
        where TInput : class
    {
        protected override Task<McpResult> HandleAsync(TInput input, McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(McpResult.Text("never"));
    }

    internal abstract class Resource : McpResource
    {
        protected internal override Task<McpContent?> ReadAsync(McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<McpContent?>(null);
    }

    internal sealed class NoAttribute : Tool<McpNoInput>;

    [McpTool("same", "One.")]
    internal sealed class SameOne : Tool<McpNoInput>;

    [McpTool("same", "Two.")]
    internal sealed class SameTwo : Tool<McpNoInput>;

    [McpTool("has space", "Text.")]
    internal sealed class BadName : Tool<McpNoInput>;

    [McpTool("blank", " ")]
    internal sealed class Blank : Tool<McpNoInput>;

    [McpTool("unlisted", "Text.")]
    internal sealed class UnlistedTool : Tool<Unlisted>;

    [McpTool("unvalidated", "Text.")]
    internal sealed class UnvalidatedTool : Tool<Unvalidated>;

    [McpTool("patch", "Text.")]
    internal sealed class PatchTool : Tool<Patch>;

    [McpTool("tree", "Text.")]
    internal sealed class TreeTool : Tool<Tree>;

    [McpTool("ability", "Text.", Ability = "nobody.registered")]
    internal sealed class AbilityTool : Tool<McpNoInput>;

    [McpTool("list", "Text.")]
    internal sealed class ListTool : McpStructuredTool<McpNoInput, List<string>>
    {
        protected override Task<McpStructuredResult<List<string>>> HandleAsync(
            McpNoInput input, McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<McpStructuredResult<List<string>>>(new List<string>());
    }

    [McpResource("notes/{id}", "relative", "Text.")]
    internal sealed class RelativeResource : Resource;

    [McpResource("notes://{id}/{id}", "twice", "Text.")]
    internal sealed class RepeatedResource : Resource;

    [McpResource("notes://x/{+path}", "operator", "Text.")]
    internal sealed class OperatorResource : Resource;
}
