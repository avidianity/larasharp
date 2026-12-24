using FluentValidation;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Mcp;
using Larasharp.Framework.Mcp.Endpoints;
using Larasharp.Framework.Mcp.Server;
using Larasharp.Framework.Mcp.Testing;
using Larasharp.Framework.Testing;
using Larasharp.Tests.McpHost;
using Xunit;

namespace Larasharp.Tests.Unit.Mcp;

public sealed class McpRegistrationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<Action<McpServerBuilder>, string> WrongServers => new()
    {
        { server => server.Tool<McpBadPrimitives.NoAttribute>(), "NoAttribute needs [McpTool]" },
        { server => server.Tool<McpBadPrimitives.SameOne>().Tool<McpBadPrimitives.SameTwo>(), "both declare 'same'" },
        { server => server.Tool<McpBadPrimitives.BadName>(), "'has space' must have" },
        { server => server.Tool<McpBadPrimitives.Blank>(), "empty string" },
        { server => server.Guard(), "at least one guard" },
        { server => server.PageSize(0), "size" },
        { server => server.AllowedOrigins("https://app.example.com/path"), "not a web origin" },
        { server => server.AllowedOrigins("app.example.com"), "not a web origin" },
        { server => server.AllowedOrigins("https://app.example.com/#part"), "not a web origin" },
        { server => server.AllowedOrigins("file:///"), "not a web origin" },
        { server => server.OAuth(oauth => oauth.AuthorizationServer("ftp://auth.example.com")), "absolute http or https URL" },
        { server => server.OAuth(oauth => oauth.AuthorizationServer("https://auth.example.com")), "needs Guard(...)" },
        { server => server.Guard("api").OAuth(_ => { }), "needs an AuthorizationServer(...)" },
        { server => server.Guard("api").Tool<ExportTool>(), "only OAuth(...) checks" },
        { server => server.Tool<ExportTool>(), "only OAuth(...) checks" },
        { server => server.Guard("api").Resource<ExportResource>(), "only OAuth(...) checks" },
        { server => server.AllowAnonymous().Prompt<ExportPrompt>(), "only OAuth(...) checks" },
        { server => server.StdioOnly().Guard("api"), "remove StdioOnly()" },
        { server => server.StdioOnly().AllowAnonymous(), "remove StdioOnly()" },
        { server => server.Guard("api").AllowAnonymous(), "remove one of them" },
        { server => server.OAuth(oauth => oauth.AuthorizationServer("auth")), "absolute http or https URL" },
        { server => server.OAuth(oauth => oauth.Resource("https://shop.example.com/mcp?tenant=1")), "without a query or fragment" },
        { server => server.OAuth(oauth => oauth.Resource("https://example.com/#part")), "absolute http or https URL" },
    };

    public static TheoryData<Action<McpServerBuilder>, string> WrongPrimitives => new()
    {
        { server => server.Tool<McpBadPrimitives.UnlistedTool>(), "Add [JsonSerializable(typeof(Unlisted))]" },
        { server => server.Tool<McpBadPrimitives.UnvalidatedTool>(), "Unvalidated has no registered validator" },
        { server => server.Tool<McpBadPrimitives.PatchTool>(), "Patch uses PatchField" },
        { server => server.Tool<McpBadPrimitives.TreeTool>(), "Tree is recursive" },
        { server => server.Tool<McpBadPrimitives.ListTool>(), "must serialize to a JSON object" },
        { server => server.Tool<McpBadPrimitives.AbilityTool>(), "'nobody.registered', which is not registered" },
        { server => server.Resource<McpBadPrimitives.RelativeResource>(), "must be absolute" },
        { server => server.Resource<McpBadPrimitives.RepeatedResource>(), "distinct {name} variables" },
        { server => server.Resource<McpBadPrimitives.OperatorResource>(), "distinct {name} variables" },
        { server => server.Json(McpShapesJson.Default).Prompt<McpShapes.ListPrompt>(), "'tags' of ListArguments is a list or an object" },
        { server => server.Json(McpShapesJson.Default).Prompt<McpShapes.ObjectPrompt>(), "'home' of ObjectArguments is a list or an object" },
        { server => server.Json(McpShapesJson.Default).Prompt<McpShapes.MapPrompt>(), "'labels' of MapArguments is a list or an object" },
    };

    [Theory]
    [MemberData(nameof(WrongServers), DisableDiscoveryEnumeration = true)]
    public void WrongServersFailWhenTheyAreRegistered(Action<McpServerBuilder> configure, string expected)
    {
        var error = Assert.ThrowsAny<Exception>(() => new ServiceCollection().AddMcpServer("docs", configure));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(WrongPrimitives), DisableDiscoveryEnumeration = true)]
    public async Task WrongPrimitivesStopStartup(Action<McpServerBuilder> configure, string expected)
    {
        await using var app = McpTestHost.Create(services => services
            .AddSingleton<IValidator<McpShapes.ListArguments>, McpShapes.ListArgumentsValidator>()
            .AddSingleton<IValidator<McpShapes.ObjectArguments>, McpShapes.ObjectArgumentsValidator>()
            .AddSingleton<IValidator<McpShapes.MapArguments>, McpShapes.MapArgumentsValidator>()
            .AddMcpServer("docs", server => configure(server.Json(McpBadJson.Default)))).Build();
        using var scope = app.Services.CreateScope();
        var check = app.Services.GetServices<IPreflightCheck>().OfType<McpPreflightCheck>().Single();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => check.CheckAsync(scope.ServiceProvider, Token));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        var failure = await Record.ExceptionAsync(() => app.Services.Mcp("docs").ListToolsAsync(Token));
        Assert.True(failure is null || failure is McpAssertionException && failure.Message.Contains(expected, StringComparison.Ordinal), failure?.Message);
    }

    [Fact]
    public async Task ServersAreFoundByName()
    {
        await using var twice = McpTestHost.Create(services => services.AddMcpServer("docs", _ => { }).AddMcpServer("docs", _ => { })).Build();
        Assert.Contains("Two MCP servers", Assert.Throws<InvalidOperationException>(() => twice.Services.Mcp("docs")).Message, StringComparison.Ordinal);
        await using var none = McpTestHost.Create(_ => { }).Build();
        Assert.Contains("Registered servers: none", Assert.Throws<InvalidOperationException>(() => none.Services.Mcp("docs")).Message, StringComparison.Ordinal);
        await using var host = McpTestHost.Build();
        Assert.Contains("open, partners, staff", Assert.Throws<InvalidOperationException>(() => host.Services.Mcp("docs")).Message, StringComparison.Ordinal);
        await using var plain = TestApplication.Create().Build();
        Assert.Contains("new McpServiceProvider()", Assert.Throws<InvalidOperationException>(() => plain.Services.Mcp("docs")).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/mcp/{tenant}", "https://example.com", "route cannot have parameters")]
    [InlineData("/mcp", null, "Set APP_URL or call Resource(...)")]
    public async Task OAuthRoutesNeedOnePublicAddress(string route, string? origin, string expected)
    {
        var builder = McpTestHost
            .Create(services => services.AddMcpServer("docs", server => server
                .Guard("api")
                .OAuth(oauth => oauth.AuthorizationServer("https://auth.example.com"))))
            .MapRoutes(routes => routes.MapMcpServer(route, "docs"));
        if (origin is not null)
            builder.WithEnv("APP_URL", origin);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.BuildHttpAsync(Token));
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStdioOnlyServerCannotBeMapped()
    {
        var builder = McpTestHost
            .Create(services => services.AddMcpServer("local", server => server.StdioOnly().Tool<ExportTool>()))
            .MapRoutes(routes => routes.MapMcpServer("/mcp", "local"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.BuildHttpAsync(Token));
        Assert.Contains("'local' is StdioOnly()", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TwoRoutesCannotShareOneMetadataAddress()
    {
        static void Protect(McpServerBuilder server, string resource) =>
            server.Guard("api").OAuth(oauth => oauth.AuthorizationServer("https://auth.example.com").Resource(resource));
        var builder = McpTestHost
            .Create(services => services
                .AddMcpServer("one", server => Protect(server, "https://a.example.com/mcp"))
                .AddMcpServer("two", server => Protect(server, "https://b.example.com/MCP/")))
            .MapRoutes(routes =>
            {
                routes.MapMcpServer("/one", "one");
                routes.MapMcpServer("/two", "two");
            });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.BuildHttpAsync(Token));
        Assert.Contains("'one' and 'two' both publish OAuth metadata at /.well-known/oauth-protected-resource/MCP", error.Message, StringComparison.Ordinal);
    }
}
