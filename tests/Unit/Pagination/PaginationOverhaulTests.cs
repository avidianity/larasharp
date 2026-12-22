using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.OpenApi;
using Larasharp.Framework.Pagination;
using Larasharp.Tests.Support.Http;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Xunit;

namespace Larasharp.Tests.Unit.Pagination;

public sealed partial class PaginationOverhaulTests
{
    [Fact]
    public async Task ScalarAndAotCompositeCursorsRoundTripAndRejectMismatchedTypes()
    {
        await using var app = TestApi.Create();
        var messages = app.Service<MessageCatalog>();

        // Built-in scalar keys encode and decode without reflection.
        AssertRoundTrip(42, messages);
        AssertRoundTrip(9_000_000_000L, messages);
        AssertRoundTrip(123.45m, messages);
        AssertRoundTrip("alpha", messages);
        AssertRoundTrip(Guid.Parse("11111111-2222-3333-4444-555555555555"), messages);
        AssertRoundTrip(new DateTimeOffset(2026, 6, 1, 12, 30, 0, TimeSpan.Zero), messages);

        // Type mismatches and numeric overflows fail with 422.
        var strQuery = PageQuery.Create(10, PageQuery.Encode("not-a-number", backward: false));
        var intQuery = PageQuery.Create(10, PageQuery.Encode(123, backward: false));
        var longQuery = PageQuery.Create(10, PageQuery.Encode(9_000_000_000L, backward: false));
        var decQuery = PageQuery.Create(10, PageQuery.Encode(123.45m, backward: false));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, Assert.Throws<HttpException>(() => strQuery.GetKey<long>(messages)).Status);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, Assert.Throws<HttpException>(() => strQuery.GetKey<decimal>(messages)).Status);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, Assert.Throws<HttpException>(() => strQuery.GetKey<Guid>(messages)).Status);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, Assert.Throws<HttpException>(() => strQuery.GetKey<DateTimeOffset>(messages)).Status);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, Assert.Throws<HttpException>(() => intQuery.GetKey<string>(messages)).Status);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, Assert.Throws<HttpException>(() => intQuery.GetKey<Guid>(messages)).Status);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, Assert.Throws<HttpException>(() => intQuery.GetKey<DateTimeOffset>(messages)).Status);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, Assert.Throws<HttpException>(() => longQuery.GetKey<int>(messages)).Status);
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, Assert.Throws<HttpException>(() => decQuery.GetKey<long>(messages)).Status);
        Assert.Throws<ArgumentOutOfRangeException>(() => PageQuery.Encode(new string('x', 450), backward: false));

        // Source-generated JsonTypeInfo<TKey> path for AOT-safe composite cursor keys.
        var rows = new[]
        {
            new CompositeKey(1, "a"),
            new CompositeKey(1, "b"),
            new CompositeKey(2, "a"),
        };
        var comparer = Comparer<CompositeKey>.Create(static (left, right) =>
        {
            var cmp = left.Bucket.CompareTo(right.Bucket);
            return cmp != 0 ? cmp : string.CompareOrdinal(left.Code, right.Code);
        });
        var typeInfo = CursorJsonContext.Default.CompositeKey;
        var first = PageFactory.Of(rows, key => key, PageQuery.Create(2), messages, typeInfo, comparer);
        Assert.True(first.HasMore);
        Assert.False(first.IsEmpty);
        var mapped = first.Map(item => $"{item.Bucket}:{item.Code}");
        Assert.Equal(["1:a", "1:b"], mapped.Data);
        Assert.Equal(first.Meta, mapped.Meta);

        var secondQuery = PageQuery.Create(2, first.Meta.NextCursor);
        Assert.Equal(new CompositeKey(1, "b"), secondQuery.GetKey(messages, typeInfo));
        var second = PageFactory.Of(rows, key => key, secondQuery, messages, typeInfo, comparer);
        Assert.Equal([new CompositeKey(2, "a")], second.Data);
        Assert.False(second.HasMore);
        Assert.NotNull(second.Meta.PrevCursor);

        var fromPage = PageFactory.From(rows, key => key, PageQuery.Create(2), typeInfo);
        Assert.Equal(2, fromPage.Data.Count);
        Assert.NotNull(fromPage.Meta.NextCursor);

        // Custom type fallback without JsonTypeInfo also round-trips.
        var fallbackCursor = PageQuery.Encode(new CompositeKey(9, "z"), backward: true);
        var fallbackQuery = PageQuery.Create(5, fallbackCursor);
        Assert.True(fallbackQuery.IsBackward);
        Assert.Equal(new CompositeKey(9, "z"), fallbackQuery.GetKey<CompositeKey>(messages));

        // Direct JsonTypeInfo Encode + null cursor GetKey.
        var explicitCursor = PageQuery.Encode(new CompositeKey(3, "c"), backward: false, typeInfo);
        Assert.Equal(new CompositeKey(3, "c"), PageQuery.Create(5, explicitCursor).GetKey(messages, typeInfo));
        Assert.Null(PageQuery.Create(5).GetKey(messages, typeInfo));
        Assert.True(PageFactory.From(Array.Empty<int>(), x => x, PageQuery.Create(5)).IsEmpty);
    }

    [Fact]
    public void PageQueryCreateValidatesPerPageAndCursor()
    {
        var defaults = PageQuery.Create();
        Assert.Equal(PageQuery.DefaultPerPage, defaults.PerPage);
        Assert.False(defaults.HasCursor);
        Assert.False(defaults.IsBackward);

        Assert.Throws<ArgumentOutOfRangeException>(() => PageQuery.Create(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PageQuery.Create(PageQuery.MaxPerPage + 1));
        Assert.Throws<ArgumentException>(() => PageQuery.Create(10, ""));
        Assert.Throws<ArgumentException>(() => PageQuery.Create(10, "not-valid-cursor!"));
        Assert.Throws<ArgumentException>(() => PageQuery.Create(10, new string('a', PageQuery.MaxCursorLength + 1)));
    }

    [Fact]
    public async Task OffsetPaginationBuildsPagesMapsItemsAndValidatesQueryParameters()
    {
        var defaults = OffsetPageQuery.Create();
        Assert.Equal(1, defaults.Page);
        Assert.Equal(PageQuery.DefaultPerPage, defaults.PerPage);
        Assert.Equal(0, defaults.Offset);
        Assert.Throws<ArgumentOutOfRangeException>(() => OffsetPageQuery.Create(0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => OffsetPageQuery.Create(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => OffsetPageQuery.Create(1, PageQuery.MaxPerPage + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PageFactory.OffsetFrom(Array.Empty<int>(), -1, defaults));

        var items = Enumerable.Range(1, 5).ToArray();
        var page1 = PageFactory.OffsetOf(items, OffsetPageQuery.Create(1, 2));
        Assert.Equal([1, 2], page1.Data);
        Assert.Equal(new OffsetPaginationMeta(1, 2, 5, 3, 1, 2), page1.Meta);
        Assert.True(page1.HasMore);
        Assert.False(page1.IsEmpty);
        var projected = page1.Map(n => n * 10);
        Assert.Equal([10, 20], projected.Data);
        Assert.Equal(page1.Meta, projected.Meta);

        var page3 = PageFactory.OffsetOf(items, OffsetPageQuery.Create(3, 2));
        Assert.Equal([5], page3.Data);
        Assert.Equal(new OffsetPaginationMeta(3, 2, 5, 3, 5, 5), page3.Meta);
        Assert.False(page3.HasMore);

        var pastEnd = PageFactory.OffsetOf(items, OffsetPageQuery.Create(4, 2));
        Assert.True(pastEnd.IsEmpty);
        Assert.Equal(new OffsetPaginationMeta(4, 2, 5, 3, null, null), pastEnd.Meta);
        Assert.False(pastEnd.HasMore);

        var empty = PageFactory.OffsetOf(Array.Empty<int>(), OffsetPageQuery.Create(1, 10));
        Assert.True(empty.IsEmpty);
        Assert.Equal(new OffsetPaginationMeta(1, 10, 0, 1, null, null), empty.Meta);

        await using var app = TestApi.Create();
        var parsedDefault = ParseOffset(app.Services, "");
        Assert.Equal(1, parsedDefault.Page);
        Assert.Equal(PageQuery.DefaultPerPage, parsedDefault.PerPage);

        var parsedEmpty = ParseOffset(app.Services, "page=&per_page=");
        Assert.Equal(1, parsedEmpty.Page);
        Assert.Equal(PageQuery.DefaultPerPage, parsedEmpty.PerPage);

        var bothInvalid = Assert.Throws<HttpException>(() => ParseOffset(app.Services, "page=0&per_page=101"));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, bothInvalid.Status);
        Assert.True(bothInvalid.Errors.ContainsKey(OffsetPageQuery.PageField));
        Assert.True(bothInvalid.Errors.ContainsKey(PageQuery.PerPageField));

        var duplicatePage = Assert.Throws<HttpException>(() => ParseOffset(app.Services, "page=1&page=2"));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, duplicatePage.Status);
        Assert.True(duplicatePage.Errors.ContainsKey(OffsetPageQuery.PageField));
    }

    [Fact]
    public async Task OffsetPageQueryBindsInHttpControllersAndPublishesOpenApiParameters()
    {
        var setup = new ApplicationBuilderOptions
        {
            OpenApi = TestRoutes.Settings,
            Services = TestRoutes.Controllers(typeof(OffsetItemsController)),
        };
        await using var app = TestApi.Create(setup);
        using var client = await app.StartClientAsync();

        using var response = await client.GetPathAsync("/v1/test-offset-items?page=2&per_page=2");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await TestApi.ReadAsync(response);
        Assert.False(json.ContainsKey("has_more"));
        Assert.False(json.ContainsKey("is_empty"));
        Assert.Equal(2, json["meta"]!["page"]!.GetValue<int>());
        Assert.Equal(2, json["meta"]!["per_page"]!.GetValue<int>());
        Assert.Equal(5, json["meta"]!["total"]!.GetValue<long>());
        Assert.Equal(3, json["meta"]!["last_page"]!.GetValue<int>());
        Assert.Equal(3, json["meta"]!["from"]!.GetValue<long>());
        Assert.Equal(4, json["meta"]!["to"]!.GetValue<long>());
        Assert.True(json["meta"]!["has_more"]!.GetValue<bool>());

        using var invalid = await client.GetPathAsync("/v1/test-offset-items?page=0");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);

        using var simpleResponse = await client.GetPathAsync("/v1/test-offset-items/simple?page=2&per_page=2");
        Assert.Equal(HttpStatusCode.OK, simpleResponse.StatusCode);
        var simpleJson = await TestApi.ReadAsync(simpleResponse);
        Assert.Equal("""{"data":[3,4],"meta":{"page":2,"per_page":2,"from":3,"to":4,"has_more":true}}""", simpleJson.ToJsonString());

        var contract = JsonNode.Parse(await PublishedContract.PublishAsync(app.Services, TestContext.Current.CancellationToken))!.AsObject();
        var parameters = contract["paths"]!["/v1/test-offset-items"]!["get"]!["parameters"]!.AsArray();
        Assert.Contains(parameters, item => item!["name"]!.GetValue<string>() == OffsetPageQuery.PageField);
        Assert.Contains(parameters, item => item!["name"]!.GetValue<string>() == PageQuery.PerPageField);
        Assert.DoesNotContain(parameters, item => item!["name"]!.GetValue<string>() == PageQuery.CursorField);
    }

    private static void AssertRoundTrip<TKey>(TKey key, MessageCatalog messages)
    {
        var cursor = PageQuery.Encode(key, backward: false);
        var query = PageQuery.Create(10, cursor);
        Assert.Equal(key, query.GetKey<TKey>(messages));
    }

    private static OffsetPageQuery ParseOffset(IServiceProvider services, string query)
    {
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.QueryString = new QueryString("?" + query);
        return OffsetPageQuery.Parse(context);
    }

    private sealed record CompositeKey(int Bucket, string Code);

    [JsonSerializable(typeof(CompositeKey))]
    private sealed partial class CursorJsonContext : JsonSerializerContext;
}
