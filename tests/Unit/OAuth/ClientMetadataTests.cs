using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Clients;
using Larasharp.Tests.Support.Http;
using Larasharp.Tests.Support.OAuth;
using System.Net;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.OAuth;

public sealed class ClientMetadataTests : IDisposable
{
    private const string Url = "https://client.example.com/client.json";
    private readonly ManualTime time = new();
    private readonly StubMetadataHandler handler = new();
    private readonly ClientMetadataFetcher fetcher;

    public ClientMetadataTests() => fetcher = new ClientMetadataFetcher(handler, time);

    public void Dispose()
    {
        fetcher.Dispose();
        handler.Dispose();
    }

    [Fact]
    public void DocumentDescribesAPublicClient()
    {
        var client = Parse(""", "grant_types": ["authorization_code", "refresh_token", "client_credentials"], "token_endpoint_auth_method": "none" """);
        Assert.NotNull(client);
        Assert.Equal("Agent", client.Name);
        Assert.False(client.IsConfidential);
        Assert.False(client.IsFirstParty);
        Assert.True(client.IsSelfRegistered);
        Assert.Equal([OAuthGrantTypes.AuthorizationCode, OAuthGrantTypes.RefreshToken], client.GrantTypes);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("""{"client_id":"https://client.example.com/other","client_name":"A","redirect_uris":["https://a.example.com/"]}""")]
    [InlineData("""{"client_id":"https://client.example.com/client.json","redirect_uris":["https://a.example.com/"]}""")]
    [InlineData("""{"client_id":"https://client.example.com/client.json","client_name":"A"}""")]
    [InlineData("""{"client_id":"https://client.example.com/client.json","client_name":"A","redirect_uris":[1]}""")]
    [InlineData("""{"client_id":"https://client.example.com/client.json","client_name":"A","redirect_uris":"https://a.example.com/"}""")]
    public void BrokenDocumentIsRefused(string json) => Assert.Null(ClientMetadataDocument.Parse(Url, Encoding.UTF8.GetBytes(json)));

    [Theory]
    [InlineData(""", "client_secret": "x" """)]
    [InlineData(""", "client_secret_expires_at": 0 """)]
    [InlineData(""", "token_endpoint_auth_method": "client_secret_basic" """)]
    [InlineData(""", "token_endpoint_auth_method": 1 """)]
    [InlineData(""", "grant_types": ["client_credentials"] """)]
    [InlineData(""", "grant_types": "authorization_code" """)]
    [InlineData(""", "response_types": ["token"] """)]
    [InlineData(""", "client_name": "Trusted\u202eApp" """)]
    [InlineData(""", "client_name": "Two\nLines" """)]
    public void UnsafeFieldIsRefused(string extra) => Assert.Null(Parse(extra));

    [Fact]
    public async Task ValidDocumentIsCachedUntilItExpires()
    {
        handler.Documents[Url] = Document();
        Assert.NotNull(await FetchAsync());
        Assert.NotNull(await FetchAsync());
        Assert.Equal(1, handler.Requests);
        time.Advance(TimeSpan.FromMinutes(6));
        Assert.NotNull(await FetchAsync());
        Assert.Equal(2, handler.Requests);
    }

    [Theory]
    [InlineData("no-store", 0, 2)]
    [InlineData("no-cache", 0, 2)]
    [InlineData("max-age=0", 0, 2)]
    [InlineData("max-age=3600", 59, 1)]
    [InlineData("max-age=3600", 61, 2)]
    [InlineData("max-age=31536000", 1441, 2)]
    public async Task CacheFollowsTheServerWithinLimits(string control, int minutes, int downloads)
    {
        handler.CacheControl = control;
        handler.Documents[Url] = Document();
        await FetchAsync();
        time.Advance(TimeSpan.FromMinutes(minutes));
        await FetchAsync();
        Assert.Equal(downloads, handler.Requests);
    }

    [Fact]
    public async Task FailuresAreNotCached()
    {
        Assert.Null(await FetchAsync());
        handler.Documents[Url] = Document(""", "padding": """ + "\"" + new string('x', ClientMetadataFetcher.MaxBytes) + "\"");
        Assert.Null(await FetchAsync());
        handler.Documents[Url] = Document();
        handler.MediaType = "text/html";
        Assert.Null(await FetchAsync());
        handler.MediaType = "application/oauth-client+json";
        handler.Status = HttpStatusCode.Redirect;
        Assert.Null(await FetchAsync());
        handler.Status = HttpStatusCode.OK;
        Assert.NotNull(await FetchAsync());
        Assert.Equal(5, handler.Requests);
    }

    [Fact]
    public async Task CacheStaysBounded()
    {
        for (var index = 0; index <= ClientMetadataFetcher.MaxEntries; index++)
        {
            var url = $"https://client.example.com/{index}";
            handler.Documents[url] = Document().Replace(Url, url, StringComparison.Ordinal);
            Assert.NotNull(await fetcher.FetchAsync(url, OAuthTestApp.Token));
            time.Advance(TimeSpan.FromMilliseconds(1));
        }

        var downloads = handler.Requests;
        await fetcher.FetchAsync("https://client.example.com/0", OAuthTestApp.Token);
        Assert.Equal(downloads + 1, handler.Requests);
        await fetcher.FetchAsync("https://client.example.com/500", OAuthTestApp.Token);
        Assert.Equal(downloads + 1, handler.Requests);
    }

    [Fact]
    public async Task CancelingTheRequestCancelsTheDownload()
    {
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fetcher.FetchAsync(Url, canceled.Token));
    }

    private Task<OAuthClient?> FetchAsync() => fetcher.FetchAsync(Url, OAuthTestApp.Token);

    private static OAuthClient? Parse(string extra) => ClientMetadataDocument.Parse(Url, Encoding.UTF8.GetBytes(Document(extra)));

    private static string Document(string extra = "") =>
        $$"""{"client_id": "{{Url}}", "client_name": "Agent", "redirect_uris": ["https://client.example.com/callback"]{{extra}}}""";
}
