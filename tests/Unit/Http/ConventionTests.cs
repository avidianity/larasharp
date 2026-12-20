using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.Pagination;
using Larasharp.Tests.Feature.Http;
using Larasharp.Tests.Support.Http;
using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

public sealed class ConventionTests
{
    [Theory]
    [InlineData(false, 372)]
    [InlineData(true, 371)]
    public async Task CursorAtTheLimitRoundTrips(bool backward, int length)
    {
        await using var app = TestApi.Create();
        var key = new string('x', length);
        var cursor = PageQuery.Encode(key, backward);
        Assert.Equal(PageQuery.MaxCursorLength, cursor.Length);
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.Request.QueryString = QueryString.Create("cursor", cursor);
        var page = PageQuery.Parse(context);
        Assert.Equal(backward, page.IsBackward);
        Assert.Equal(key, page.GetKey<string>(app.Service<MessageCatalog>()));
        Assert.Throws<ArgumentOutOfRangeException>(() => PageQuery.Encode(key + "x", backward));
        Assert.Throws<ArgumentNullException>(() => PageQuery.Encode<string?>(null, backward));
    }

    [Fact]
    public async Task AnEmptyListHasDataAndMeta()
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        using var response = await api.GetPathAsync("/v1/test-widgets");
        var body = await TestApi.ReadAsync(response);
        Assert.Equal("""{"data":[],"meta":{"per_page":50,"next_cursor":null,"prev_cursor":null}}""", body.ToJsonString());
    }

    [Fact]
    public async Task CursorsTraverseEveryRecordOnceInBothDirections()
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        var store = app.Service<WidgetStore>();
        for (var index = 1; index <= 5; index++)
        {
            store.Add("Widget " + index, index);
        }

        var forward = new List<long>();
        var pages = new List<JsonObject>();
        string? cursor = null;
        do
        {
            using var response = await api.GetPathAsync("/v1/test-widgets?per_page=2" + (cursor is null ? string.Empty : "&cursor=" + cursor));
            var page = await TestApi.ReadAsync(response);
            pages.Add(page);
            forward.AddRange(page["data"]!.AsArray().Select(item => item!["id"]!.GetValue<long>()));
            cursor = page["meta"]?["next_cursor"]?.GetValue<string>();
        }
        while (cursor is not null);

        Assert.Equal([1L, 2, 3, 4, 5], forward);
        Assert.Null(pages[0]["meta"]?["prev_cursor"]);
        using var back = await api.GetPathAsync("/v1/test-widgets?per_page=2&cursor=" + pages[2]["meta"]?["prev_cursor"]);
        var previous = await TestApi.ReadAsync(back);
        Assert.Equal([3L, 4], previous["data"]!.AsArray().Select(item => item!["id"]!.GetValue<long>()));
        Assert.NotNull(previous["meta"]?["prev_cursor"]);
    }

    [Theory]
    [InlineData("per_page=0", "per_page")]
    [InlineData("per_page=101", "per_page")]
    [InlineData("per_page=abc", "per_page")]
    [InlineData("cursor=not-a-cursor!", "cursor")]
    [InlineData("cursor=eyJhZnRlciI6MSwiYWZ0ZXIiOjJ9", "cursor")]
    [InlineData("cursor=eyJzaWRld2F5cyI6MX0", "cursor")]
    [InlineData("cursor=eyJhZnRlciI6Im5vdC1hLW51bWJlciJ9", "cursor")]
    public async Task MalformedPagingParametersFailValidation(string query, string field)
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        app.Service<WidgetStore>().Add("Widget", 1);
        using var response = await api.GetPathAsync("/v1/test-widgets?" + query);
        var body = await TestApi.ReadAsync(response);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.True(ErrorTests.Errors(body).ContainsKey(field), body.ToJsonString());
    }

    [Fact]
    public async Task PatchTellsAbsentFromNullFromSupplied()
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        var widget = app.Service<WidgetStore>().Add("Bolt", 5, "keep");
        var path = "/v1/test-widgets/" + widget.Id;
        using var rename = await api.SendJsonAsync(HttpMethod.Patch, path, """{"name":"Nut"}""");
        var renamed = await TestApi.ReadAsync(rename);
        Assert.Equal(("Nut", 5, "keep"), (renamed["name"]!.GetValue<string>(), renamed["quantity"]!.GetValue<int>(), renamed["notes"]!.GetValue<string>()));
        using var clear = await api.SendJsonAsync(HttpMethod.Patch, path, """{"notes":null}""");
        var cleared = await TestApi.ReadAsync(clear);
        Assert.Equal("Nut", cleared["name"]!.GetValue<string>());
        Assert.Null(cleared["notes"]);
        using var invalid = await api.SendJsonAsync(HttpMethod.Patch, path, """{"name":null}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Equal("The name field is required.", ErrorTests.Errors(await TestApi.ReadAsync(invalid))["name"]?[0]?.GetValue<string>());
    }

    [Fact]
    public async Task JsonUsesSnakeCaseAndRejectsUnknownFields()
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        using var camel = await api.SendJsonAsync(HttpMethod.Post, "/v1/test-widgets", """{"name":"Bolt","quantity":5,"availableOn":"2026-01-01"}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, camel.StatusCode);
        Assert.True(ErrorTests.Errors(await TestApi.ReadAsync(camel)).ContainsKey("availableOn"));
    }

    [Fact]
    public async Task IdempotentRequestsReplayTheFirstResponse()
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        const string Body = """{"name":"Bolt","quantity":5}""";
        var first = await SendTextAsync(api, Body, "key-1");
        var second = await SendTextAsync(api, Body, "key-1");
        Assert.Equal(first.Body, second.Body);
        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.Created), (first.Status, second.Status));
        Assert.True(second.Replayed);
        Assert.Equal(1, app.Service<WidgetStore>().Handled);
    }

    [Fact]
    public async Task ConcurrentIdenticalRequestsRunTheActionOnce()
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => SendTextAsync(api, """{"name":"Bolt","quantity":5}""", "race")));
        Assert.Single(results.Select(result => result.Body).Distinct(StringComparer.Ordinal));
        Assert.Equal(1, app.Service<WidgetStore>().Handled);
    }

    [Fact]
    public async Task AKeyIsScopedToTheCallerOperationAndBody()
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        await SendTextAsync(api, """{"name":"Bolt","quantity":5}""", "shared");
        var changed = await SendTextAsync(api, """{"name":"Nut","quantity":5}""", "shared");
        Assert.Equal(HttpStatusCode.Conflict, changed.Status);
        Assert.Contains("idempotency_key_reused", changed.Body, StringComparison.Ordinal);
        Assert.Equal(1, app.Service<WidgetStore>().Handled);
    }

    [Fact]
    public async Task ActiveRequestRetainsItsKeyAcrossExpiry()
    {
        var time = new ManualTime();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = services =>
            {
                TestRoutes.Controllers(typeof(SlowController))(services);
                services.AddSingleton<TimeProvider>(time);
                services.AddSingleton<Func<Task>>(async () =>
                {
                    if (Interlocked.Increment(ref calls) == 1)
                    {
                        started.SetResult();
                        await finish.Task.WaitAsync(TestApi.Cancellation).ConfigureAwait(false);
                    }
                });
            },
        });
        using var client = await app.StartClientAsync();
        async Task RetryAsync()
        {
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestApi.Cancellation).ConfigureAwait(true);
                time.Advance(TimeSpan.FromHours(25));
                var second = await SendTextAsync(client, "{ }", "slow", "/v1/slow").ConfigureAwait(true);
                Assert.Equal(HttpStatusCode.Conflict, second.Status);
            }
            finally
            {
                finish.SetResult();
            }
        }
        await Task.WhenAll(SendTextAsync(client, "{}", "slow", "/v1/slow"), RetryAsync());
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task KeysExpireAfterTheirLifetime()
    {
        var time = new ManualTime();
        await using var app = TestApi.Create(Widgets.Setup(services: services => services.AddSingleton<TimeProvider>(time)));
        using var api = await app.StartClientAsync();
        await SendTextAsync(api, """{"name":"Bolt","quantity":5}""", "old");
        time.Advance(TimeSpan.FromHours(24));
        var again = await SendTextAsync(api, """{"name":"Bolt","quantity":5}""", "old");
        Assert.False(again.Replayed);
        Assert.Equal(2, app.Service<WidgetStore>().Handled);
    }

    [Fact]
    public async Task AnUncertainOutcomeIsReplayedInsteadOfResubmitted()
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        using var missing = await api.SendJsonAsync(HttpMethod.Post, "/v1/test-charges", """{"amount":10}""");
        Assert.True(ErrorTests.Errors(await TestApi.ReadAsync(missing)).ContainsKey(IdempotencyMiddleware.Field));
        const string Body = """{"amount":10}""";
        const string Path = "/v1/test-charges";
        using var first = await api.SendJsonAsync(HttpMethod.Post, Path, Body, "same");
        Assert.Equal(HttpStatusCode.BadGateway, first.StatusCode);
        using var retry = await api.SendJsonAsync(HttpMethod.Post, Path, Body, "same");
        Assert.Equal(HttpStatusCode.BadGateway, retry.StatusCode);
        Assert.True(retry.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        var current = retry.Headers.GetValues(RequestContext.RequestIdHeader).Single();
        Assert.NotEqual(first.Headers.GetValues(RequestContext.RequestIdHeader).Single(), current);
        Assert.Equal(1, app.Service<WidgetStore>().Handled);
        Assert.Equal(current, (await TestApi.ReadAsync(retry))["request_id"]?.GetValue<string>());
    }

    private static async Task<(HttpStatusCode Status, string Body, bool Replayed)> SendTextAsync(
        HttpClient api,
        string json,
        string key,
        string path = "/v1/test-widgets")
    {
        using var response = await api.SendJsonAsync(HttpMethod.Post, path, json, key).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(TestApi.Cancellation).ConfigureAwait(false);
        var replayed = response.Headers.Contains(IdempotencyMiddleware.ReplayedHeader);
        return (response.StatusCode, StripRequestId(body), replayed);
    }

    private static string StripRequestId(string body) =>
        JsonNode.Parse(body) is JsonObject json && json.Remove("request_id") ? json.ToJsonString() : body;
}
