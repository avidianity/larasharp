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
    private const string Caller = "anonymous:192.0.2.1";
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
    public async Task EveryFailureIsRememberedBriefly()
    {
        await CheckAsync(() => handler.Documents.Clear());
        await CheckAsync(() => handler.Documents[Url] = Document($", \"padding\": \"{new string('x', ClientMetadataFetcher.MaxBytes)}\""));
        await CheckAsync(() => handler.MediaType = "text/html");
        await CheckAsync(() => handler.Status = HttpStatusCode.Redirect);

        async Task CheckAsync(Action breakHost)
        {
            var before = handler.Requests;
            (handler.MediaType, handler.Status) = ("application/oauth-client+json", HttpStatusCode.OK);
            handler.Documents[Url] = Document();
            breakHost();
            Assert.Null(await FetchAsync().ConfigureAwait(false));
            Assert.Null(await FetchAsync().ConfigureAwait(false));
            Assert.Equal(before + 1, handler.Requests);

            (handler.MediaType, handler.Status) = ("application/oauth-client+json", HttpStatusCode.OK);
            handler.Documents[Url] = Document();
            time.Advance(TimeSpan.FromSeconds(31));
            Assert.NotNull(await FetchAsync().ConfigureAwait(false));
            time.Advance(TimeSpan.FromMinutes(6));
        }
    }

    [Fact]
    public async Task HangingHostDoesNotDelayOtherHosts()
    {
        handler.Hang(url => url.Host == "slow.example.com");
        handler.Documents[Url] = Document();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(OAuthTestApp.Token);
        var hanging = Enumerable.Range(0, 16)
            .Select(index => fetcher.FetchAsync($"https://slow.example.com/{index}", Caller, stop.Token)).ToArray();

        var client = await FetchAsync().WaitAsync(TimeSpan.FromSeconds(2), OAuthTestApp.Token);

        Assert.NotNull(client);
        Assert.InRange(handler.Requests, 2, 5);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(hanging));
        Assert.All(hanging, task => Assert.True(task.IsCanceled));
    }

    [Fact]
    public async Task WaitingRequestsShareOneDownload()
    {
        handler.Documents[Url] = Document();
        var clients = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => FetchAsync()));
        Assert.All(clients, Assert.NotNull);
        Assert.InRange(handler.Requests, 1, 2);
    }

    [Fact]
    public async Task EveryLimitGivesUpInTime()
    {
        var slots = new DownloadSlots(perCallerAndHost: 1, perCaller: 2, perHost: 2, total: 3);
        var hold = new TaskCompletionSource<string?>();
        Task<string?>[] held = [Hold("one", "a"), Hold("one", "b")];
        Assert.Null(await TryAsync("one", "a"));
        Assert.Null(await TryAsync("one", "c"));
        Assert.Equal("done", await TryAsync("two", "a"));

        held = [.. held, Hold("two", "a")];
        Assert.Null(await TryAsync("three", "a"));
        Assert.Null(await TryAsync("three", "c"));

        hold.SetResult("first");
        Assert.All(await Task.WhenAll(held), result => Assert.Equal("first", result));
        Assert.Equal("done", await TryAsync("one", "a"));

        Task<string?> Hold(string caller, string host) => RunAsync(caller, host, 5_000, hold.Task);

        Task<string?> TryAsync(string caller, string host) => RunAsync(caller, host, 20, Task.FromResult<string?>("done"));

        Task<string?> RunAsync(string caller, string host, int patience, Task<string?> work) =>
            slots.RunAsync(caller, host, TimeSpan.FromMilliseconds(patience), () => work, OAuthTestApp.Token);
    }

    [Fact]
    public async Task LateFailureKeepsTheNewerSuccess()
    {
        var release = new TaskCompletionSource();
        handler.Documents[Url] = Document();
        handler.BeforeAnswer = (_, _) => handler.Requests == 1 ? FailLaterAsync() : Task.CompletedTask;
        var late = FetchAsync();
        Assert.NotNull(await FetchAsync());

        release.SetResult();

        Assert.NotNull(await late.ConfigureAwait(true));
        Assert.NotNull(await FetchAsync());
        Assert.Equal(2, handler.Requests);

        async Task FailLaterAsync()
        {
            await release.Task.ConfigureAwait(false);
            throw new HttpRequestException("The host closed the connection.");
        }
    }

    [Fact]
    public async Task CacheStaysBounded()
    {
        for (var index = 0; index <= ClientMetadataFetcher.MaxEntries; index++)
        {
            var url = $"https://client.example.com/{index}";
            handler.Documents[url] = Document().Replace(Url, url, StringComparison.Ordinal);
            Assert.NotNull(await fetcher.FetchAsync(url, Caller, OAuthTestApp.Token));
            time.Advance(TimeSpan.FromMilliseconds(1));
        }

        var downloads = handler.Requests;
        await fetcher.FetchAsync("https://client.example.com/0", Caller, OAuthTestApp.Token);
        Assert.Equal(downloads + 1, handler.Requests);
        await fetcher.FetchAsync("https://client.example.com/500", Caller, OAuthTestApp.Token);
        Assert.Equal(downloads + 1, handler.Requests);
    }

    [Fact]
    public async Task CancelingTheRequestCancelsTheDownload()
    {
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fetcher.FetchAsync(Url, Caller, canceled.Token));
    }

    private Task<OAuthClient?> FetchAsync() => fetcher.FetchAsync(Url, Caller, OAuthTestApp.Token);

    private static OAuthClient? Parse(string extra) => ClientMetadataDocument.Parse(Url, Encoding.UTF8.GetBytes(Document(extra)));

    private static string Document(string extra = "") =>
        $$"""{"client_id": "{{Url}}", "client_name": "Agent", "redirect_uris": ["https://client.example.com/callback"]{{extra}}}""";
}
