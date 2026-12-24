using Larasharp.Framework.Mcp;
using Larasharp.Framework.Mcp.Server;
using Larasharp.Framework.Mcp.Testing;
using Larasharp.Framework.Testing;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Larasharp.Tests.Unit.Mcp;

public sealed class McpResourceMatchTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("notes://team/annual-report", "report")]
    [InlineData("notes://team/other", "team")]
    [InlineData("notes://home/other", "any")]
    [InlineData("notes://team/pinned", "team")]
    [InlineData("notes://team/secret-plan", "team")]
    public async Task TheMostSpecificResourceTheCallerMayUseAnswers(string address, string expected)
    {
        await using var app = Build();
        var note = (await app.Services.Mcp("notes").ReadResourceAsync(address, Token)).AssertOk();
        note.AssertSee(expected).AssertDontSee("hidden");
    }

    [Fact]
    public async Task ACheckThatThrowsHidesTheResource()
    {
        await using var app = McpTestHost.Create(services => services.AddMcpServer("notes", server => server
            .Resource<McpNotes.TeamNote>()
            .Resource<McpNotes.ThrowingNote>())).Build();
        (await app.Services.Mcp("notes").ReadResourceAsync("notes://team/thrown-plan", Token)).AssertOk().AssertSee("team");
    }

    [Fact]
    public async Task AHiddenResourceAnswersLikeAMissingOne()
    {
        await using var app = Build();
        var client = app.Services.Mcp("notes");
        var hidden = (await client.ReadResourceAsync("private://a", Token)).AssertRefused();
        var missing = (await client.ReadResourceAsync("missing://a", Token)).AssertRefused();
        Assert.Equal(missing.Text, hidden.Text);
        Assert.Null(hidden.Exception);
    }

    [Fact]
    public async Task TemplatePagesListEveryVisibleTemplateOnce()
    {
        await using var app = Build();
        using var scope = app.Services.CreateScope();
        var server = McpServerRegistry.From(app.Services).Get("notes");
        server.PageSize = 1;
        var call = new McpInvocation(server, scope.ServiceProvider, null, null);
        var names = new List<string>();
        string? cursor = null;
        do
        {
            var page = await McpListCalls.TemplatesAsync(call, new ListResourceTemplatesRequestParams { Cursor = cursor }, Token);
            names.AddRange(page.ResourceTemplates.Select(template => template.Name));
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        Assert.Equal(["team-note", "report", "any-note"], names);
    }

    private static TestApplication Build() => McpTestHost.Create(services => services.AddMcpServer("notes", server => server
        .Resource<McpNotes.AnyNote>()
        .Resource<McpNotes.TeamNote>()
        .Resource<McpNotes.ReportNote>()
        .Resource<McpNotes.HiddenPinnedNote>()
        .Resource<McpNotes.HiddenSecretNote>()
        .Resource<McpNotes.HiddenOnlyNote>())).Build();
}
