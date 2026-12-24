using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Mcp;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Tests.Unit.Mcp;

/// <summary>Resources whose addresses overlap.</summary>
[SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Dependency injection creates them.")]
internal static class McpNotes
{
    internal abstract class Note(string text) : McpResource
    {
        protected internal override Task<McpContent?> ReadAsync(McpRequest request, CancellationToken cancellationToken) =>
            Task.FromResult<McpContent?>(McpContent.Text(text));
    }

    [McpResource("notes://team/{name}", "team-note", "A note of the team.")]
    internal sealed class TeamNote() : Note("team");

    [McpResource("notes://{area}/annual-report", "report", "The yearly report of an area.")]
    internal sealed class ReportNote() : Note("report");

    [McpResource("notes://{area}/{name}", "any-note", "Any note.")]
    internal sealed class AnyNote() : Note("any");

    [McpResource("notes://team/pinned", "pinned", "The pinned note.")]
    internal sealed class HiddenPinnedNote() : Note("hidden")
    {
        protected internal override ValueTask<bool> AuthorizeAsync(McpRequest request, CancellationToken cancellationToken) => ValueTask.FromResult(false);
    }

    [McpResource("notes://team/secret-{name}", "secret", "A secret note.")]
    internal sealed class HiddenSecretNote() : Note("hidden")
    {
        protected internal override ValueTask<bool> AuthorizeAsync(McpRequest request, CancellationToken cancellationToken) => ValueTask.FromResult(false);
    }

    [McpResource("notes://team/thrown-{name}", "thrown", "A note whose check throws.")]
    internal sealed class ThrowingNote() : Note("hidden")
    {
        protected internal override ValueTask<bool> AuthorizeAsync(McpRequest request, CancellationToken cancellationToken) =>
            throw HttpException.Forbidden("Not for you.");
    }

    [McpResource("notes://team/scoped-{name}", "scoped", "A note that needs a scope.", Scopes = ["notes:secret"])]
    internal sealed class ScopedNote() : Note("scoped");

    [McpResource("private://{name}", "private", "Always hidden.")]
    internal sealed class HiddenOnlyNote() : Note("hidden")
    {
        protected internal override ValueTask<bool> AuthorizeAsync(McpRequest request, CancellationToken cancellationToken) => ValueTask.FromResult(false);
    }
}
