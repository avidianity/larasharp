using Larasharp.Framework.Mcp;
using Larasharp.Framework.Mcp.Server;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using System.Security.Claims;
using Xunit;

namespace Larasharp.Tests.Unit.Mcp;

public sealed class McpPagingTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CursorsWalkEveryVisibleEntryOnce()
    {
        await using var app = McpTestHost.Build();
        using var scope = app.Services.CreateScope();
        var server = McpServerRegistry.From(app.Services).Get("open");
        server.PageSize = 2;
        var call = new McpInvocation(server, scope.ServiceProvider, null, null);
        var names = new List<string>();
        var pages = 0;
        string? cursor = null;
        do
        {
            var page = await McpListCalls.ToolsAsync(call, new ListToolsRequestParams { Cursor = cursor }, Token);
            Assert.InRange(page.Tools.Count, 1, 2);
            names.AddRange(page.Tools.Select(tool => tool.Name));
            cursor = page.NextCursor;
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(["broken", "find-order", "import", "ping", "receipt", "slow"], names);
        Assert.Equal(3, pages);
    }

    [Theory]
    [InlineData("%%%")]
    [InlineData("_w")]
    public async Task InvalidCursorsAreRefused(string cursor)
    {
        await using var app = McpTestHost.Build();
        using var scope = app.Services.CreateScope();
        var call = new McpInvocation(McpServerRegistry.From(app.Services).Get("open"), scope.ServiceProvider, null, null);
        var error = await Assert.ThrowsAsync<McpProtocolException>(
            () => McpListCalls.ToolsAsync(call, new ListToolsRequestParams { Cursor = cursor }, Token));
        Assert.Equal(McpErrorCode.InvalidParams, error.ErrorCode);
    }

    [Theory]
    [InlineData("notes://a%20b/c", "a b", "c")]
    [InlineData("notes://a/..%2Fc", "a", "../c")]
    [InlineData("notes://a/b/c", null, null)]
    [InlineData("notes://a/b?c", null, null)]
    [InlineData("notes://a/b\n", "a", "b\n")]
    [InlineData("other://a/b", null, null)]
    public void TemplateVariablesStayInsideOneSegment(string address, string? folder, string? note)
    {
        var template = new McpUriTemplate(new McpEntry<McpResourceAttribute>(
            "notes://{folder}/{note}", typeof(object), new McpResourceAttribute("notes://{folder}/{note}", "note", "A note.")));
        var variables = template.Match(address);
        Assert.Equal(folder, variables?["folder"]);
        Assert.Equal(note, variables?["note"]);
    }

    [Fact]
    public void AMissingTemplateVariableIsAnError()
    {
        var request = new McpRequest("docs", null, null, new Dictionary<string, string> { ["folder"] = "a" });
        Assert.Equal("a", request.Variable("folder"));
        Assert.Contains("no variable 'note'", Assert.Throws<ArgumentException>(() => request.Variable("note")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AudiencesAndScopesComeFromClaims()
    {
        const string Resource = "https://example.com/mcp";
        var options = new McpOAuthOptions();
        var user = User(("aud", "https://other.example.com"), ("aud", Resource + "/"), ("scope", "a b"), ("scp", "c"));
        Assert.True(options.Audience(user, Resource));
        Assert.False(options.Audience(User(("aud", "https://example.com")), Resource));
        Assert.False(options.Audience(User(), Resource));
        Assert.Equal(["a", "b", "c"], options.GrantedScopes(user));

        options.ValidateAudience((_, resource) => resource == Resource).ReadScopesWith(_ => ["all"]);
        Assert.True(options.Audience(User(), Resource));
        Assert.Equal(["all"], options.GrantedScopes(user));
    }

    private static ClaimsPrincipal User(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(claim => new Claim(claim.Type, claim.Value)), "token"));
}
