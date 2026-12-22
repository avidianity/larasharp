using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Pagination;
using Larasharp.Tests.Support.Http;
using System.Globalization;
using System.Text.Json.Serialization;
using Xunit;

namespace Larasharp.Tests.Unit.Pagination;

public sealed partial class PaginationFeaturesTests
{
    [Fact]
    public void OffsetFromDoesNotOverflowLastPageNearLongMaxValue()
    {
        var query = OffsetPageQuery.Create(1, 100);
        var page = PageFactory.OffsetFrom([1], long.MaxValue, query);
        Assert.Equal(int.MaxValue, page.Meta.LastPage);
        Assert.True(page.HasMore);
        Assert.Equal(1, page.Count());
        Assert.True(page.OnFirstPage());
        Assert.False(page.OnLastPage());
        Assert.True(page.HasPages());
        Assert.Null(page.PreviousPage());
        Assert.Equal(2, page.NextPage());
    }

    [Fact]
    public async Task ExtendedAotScalarCursorKeysRoundTripAndRejectMismatches()
    {
        await using var app = TestApi.Create();
        var messages = app.Service<MessageCatalog>();

        AssertRoundTrip((short)32000, messages);
        AssertRoundTrip(4_000_000_000u, messages);
        AssertRoundTrip(18_000_000_000_000_000_000UL, messages);
        AssertRoundTrip(new DateTime(2026, 6, 15, 8, 30, 0, DateTimeKind.Utc), messages);
        AssertRoundTrip(new DateOnly(2026, 6, 15), messages);
        AssertRoundTrip(new TimeOnly(14, 45, 30, 125), messages);

        var strQuery = PageQuery.Create(10, PageQuery.Encode("bad", backward: false));
        var numQuery = PageQuery.Create(10, PageQuery.Encode(42, backward: false));
        var bigQuery = PageQuery.Create(10, PageQuery.Encode(100_000L, backward: false));
        var negQuery = PageQuery.Create(10, PageQuery.Encode(-1, backward: false));

        Assert422(() => strQuery.GetKey<short>(messages));
        Assert422(() => strQuery.GetKey<uint>(messages));
        Assert422(() => strQuery.GetKey<ulong>(messages));
        Assert422(() => strQuery.GetKey<DateTime>(messages));
        Assert422(() => strQuery.GetKey<DateOnly>(messages));
        Assert422(() => strQuery.GetKey<TimeOnly>(messages));
        Assert422(() => numQuery.GetKey<DateTime>(messages));
        Assert422(() => numQuery.GetKey<DateOnly>(messages));
        Assert422(() => numQuery.GetKey<TimeOnly>(messages));
        Assert422(() => bigQuery.GetKey<short>(messages));
        Assert422(() => negQuery.GetKey<uint>(messages));
        Assert422(() => negQuery.GetKey<ulong>(messages));
    }

    [Fact]
    public async Task OfDescendingTraversesForwardAndBackwardForScalarsAndCompositeKeys()
    {
        await using var app = TestApi.Create();
        var messages = app.Service<MessageCatalog>();
        var items = new[] { 50, 40, 30, 20, 10 };

        var first = PageFactory.OfDescending(items, value => value, PageQuery.Create(2), messages);
        Assert.Equal([50, 40], first.Data);
        Assert.True(first.OnFirstPage());
        Assert.False(first.OnLastPage());
        Assert.True(first.HasPages());
        Assert.Equal(2, first.Count());
        Assert.Null(first.Meta.PrevCursor);
        Assert.NotNull(first.Meta.NextCursor);

        var second = PageFactory.OfDescending(items, value => value, PageQuery.Create(2, first.Meta.NextCursor), messages);
        Assert.Equal([30, 20], second.Data);
        Assert.False(second.OnFirstPage());
        Assert.False(second.OnLastPage());
        Assert.NotNull(second.Meta.PrevCursor);
        Assert.NotNull(second.Meta.NextCursor);

        var third = PageFactory.OfDescending(items, value => value, PageQuery.Create(2, second.Meta.NextCursor), messages);
        Assert.Equal([10], third.Data);
        Assert.True(third.OnLastPage());
        Assert.Null(third.Meta.NextCursor);
        Assert.NotNull(third.Meta.PrevCursor);

        var backToSecond = PageFactory.OfDescending(items, value => value, PageQuery.Create(2, third.Meta.PrevCursor), messages);
        Assert.Equal([30, 20], backToSecond.Data);
        Assert.NotNull(backToSecond.Meta.PrevCursor);

        var backToFirst = PageFactory.OfDescending(items, value => value, PageQuery.Create(2, backToSecond.Meta.PrevCursor), messages);
        Assert.Equal([50, 40], backToFirst.Data);
        Assert.Null(backToFirst.Meta.PrevCursor);
        Assert.NotNull(backToFirst.Meta.NextCursor);

        var compositeRows = new[] { new DescendingKey(2, "b"), new DescendingKey(2, "a"), new DescendingKey(1, "z") };
        var typeInfo = FeaturesCursorJsonContext.Default.DescendingKey;
        var compFirst = PageFactory.OfDescending(compositeRows, row => row, PageQuery.Create(2), messages, typeInfo);
        Assert.Equal([new DescendingKey(2, "b"), new DescendingKey(2, "a")], compFirst.Data);
        var compSecond = PageFactory.OfDescending(compositeRows, row => row, PageQuery.Create(2, compFirst.Meta.NextCursor), messages, typeInfo);
        Assert.Equal([new DescendingKey(1, "z")], compSecond.Data);
        Assert.Null(compSecond.Meta.NextCursor);
    }

    [Fact]
    public void SimplePaginationStreamsLazilyAndExposesNavigationState()
    {
        var yielded = 0;
        IEnumerable<int> LazyStream()
        {
            for (var index = 1; index <= 100; index++)
            {
                yielded++;
                yield return index;
            }
        }

        var lazyPage = PageFactory.SimpleOf(LazyStream(), OffsetPageQuery.Create(2, 3));
        Assert.Equal([4, 5, 6], lazyPage.Data);
        Assert.Equal(7, yielded);
        Assert.Equal(new SimplePaginationMeta(2, 3, 4, 6, HasMore: true), lazyPage.Meta);
        Assert.Equal(3, lazyPage.Count());
        Assert.True(lazyPage.HasMore);
        Assert.False(lazyPage.IsEmpty);
        Assert.False(lazyPage.OnFirstPage());
        Assert.False(lazyPage.OnLastPage());
        Assert.True(lazyPage.HasPages());
        Assert.Equal(1, lazyPage.PreviousPage());
        Assert.Equal(3, lazyPage.NextPage());

        var list = new[] { 10, 20, 30, 40 };
        var first = PageFactory.SimpleOf(list, OffsetPageQuery.Create(1, 2));
        Assert.True(first.OnFirstPage());
        Assert.False(first.OnLastPage());
        Assert.Null(first.PreviousPage());
        Assert.Equal(2, first.NextPage());

        var last = PageFactory.SimpleOf(list, OffsetPageQuery.Create(2, 2));
        Assert.Equal([30, 40], last.Data);
        Assert.False(last.HasMore);
        Assert.True(last.OnLastPage());
        Assert.Null(last.NextPage());
        Assert.Equal(1, last.PreviousPage());

        var pastEnd = PageFactory.SimpleOf(list, OffsetPageQuery.Create(5, 2));
        Assert.True(pastEnd.IsEmpty);
        Assert.Equal(new SimplePaginationMeta(5, 2, null, null, HasMore: false), pastEnd.Meta);

        var single = PageFactory.SimpleFrom([99], OffsetPageQuery.Create(1, 10));
        Assert.False(single.HasPages());
        Assert.Equal(["99"], single.Map(value => value.ToString(CultureInfo.InvariantCulture)).Data);
    }

    [Fact]
    public async Task MapAsyncProjectsAllPageTypesWhilePreservingMetadata()
    {
        var cursorPage = PageFactory.From([1, 2, 3], value => value, PageQuery.Create(2));
        var projectedCursor = await cursorPage.MapAsync((value, _) => ValueTask.FromResult(value * 10), TestContext.Current.CancellationToken);
        Assert.Equal([10, 20], projectedCursor.Data);
        Assert.Equal(cursorPage.Meta, projectedCursor.Meta);

        var offsetPage = PageFactory.OffsetOf([1, 2, 3], OffsetPageQuery.Create(1, 2));
        var projectedOffset = await offsetPage.MapAsync((value, _) => ValueTask.FromResult($"item-{value}"), TestContext.Current.CancellationToken);
        Assert.Equal(["item-1", "item-2"], projectedOffset.Data);
        Assert.Equal(offsetPage.Meta, projectedOffset.Meta);

        var simplePage = PageFactory.SimpleOf([1, 2, 3], OffsetPageQuery.Create(1, 2));
        var projectedSimple = await simplePage.MapAsync((value, _) => ValueTask.FromResult(value + 100), TestContext.Current.CancellationToken);
        Assert.Equal([101, 102], projectedSimple.Data);
        Assert.Equal(simplePage.Meta, projectedSimple.Meta);
    }

    [Fact]
    public void PaginationLinksBuildsUrlsPreservesQueryStringsAppendsParametersAndFragments()
    {
        var offset = PageFactory.OffsetFrom([11, 12], 50, OffsetPageQuery.Create(2, 10));
        var context = new DefaultHttpContext();
        context.Request.Path = "/v1/orders";
        context.Request.QueryString = new QueryString("?page=2&per_page=10&status=open&tag=a&tag=b");

        var links = offset.Links(context.Request)
            .Appends("sort", "created_at")
            .Appends([new KeyValuePair<string, string?>("status", "paid"), new KeyValuePair<string, string?>("tag", null)])
            .Fragment("#results");

        Assert.Equal("/v1/orders", links.Path);
        Assert.Equal("/v1/orders?per_page=10&sort=created_at&status=paid&page=1#results", links.FirstPageUrl);
        Assert.Equal("/v1/orders?per_page=10&sort=created_at&status=paid&page=5#results", links.LastPageUrl);
        Assert.Equal("/v1/orders?per_page=10&sort=created_at&status=paid&page=1#results", links.PreviousPageUrl);
        Assert.Equal("/v1/orders?per_page=10&sort=created_at&status=paid&page=3#results", links.NextPageUrl);

        var range = links.WithPath("/custom/orders?tenant=acme").Fragment(null).GetUrlRange(2, 3);
        Assert.Equal("/custom/orders?tenant=acme&per_page=10&sort=created_at&status=paid&page=2", range[2]);
        Assert.Equal("/custom/orders?tenant=acme&per_page=10&sort=created_at&status=paid&page=3", range[3]);

        // Duplicate nav key appended explicitly is never emitted twice.
        var deduped = offset.Links("/v1/orders").Appends("page", "99");
        Assert.Equal("/v1/orders?page=2", deduped.Url(2));

        // Empty request path falls back to "/".
        var rootContext = new DefaultHttpContext();
        Assert.Equal("/", offset.Links(rootContext.Request).Path);

        // Simple links omit LastPageUrl and render Previous/Next only.
        var simple = PageFactory.SimpleOf(Enumerable.Range(1, 5), OffsetPageQuery.Create(2, 2));
        var simpleLinks = simple.Links(context.Request);
        Assert.Equal("/v1/orders?per_page=10&status=open&tag=a&tag=b&page=1", simpleLinks.FirstPageUrl);
        Assert.Null(simpleLinks.LastPageUrl);
        Assert.Equal("/v1/orders?per_page=10&status=open&tag=a&tag=b&page=1", simpleLinks.PreviousPageUrl);
        Assert.Equal("/v1/orders?per_page=10&status=open&tag=a&tag=b&page=3", simpleLinks.NextPageUrl);
        Assert.Equal(["Previous", "Next"], simpleLinks.Elements().Select(item => item.Label));

        // Cursor links omit FirstPageUrl/LastPageUrl and encode cursor query parameter.
        var cursorPage = new Page<int>([3, 4], new PaginationMeta(2, "next-tok", "prev-tok"));
        var cursorLinks = cursorPage.Links(context.Request);
        Assert.Null(cursorLinks.FirstPageUrl);
        Assert.Null(cursorLinks.LastPageUrl);
        Assert.Equal("/v1/orders?per_page=10&status=open&tag=a&tag=b&cursor=prev-tok", cursorLinks.PreviousPageUrl);
        Assert.Equal("/v1/orders?per_page=10&status=open&tag=a&tag=b&cursor=next-tok", cursorLinks.NextPageUrl);
        Assert.Equal(["Previous", "Next"], cursorLinks.Elements().Select(item => item.Label));

        // Validation guards.
        Assert.Throws<ArgumentOutOfRangeException>(() => links.OnEachSide(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => links.Url(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => links.GetUrlRange(3, 2));
        Assert.Throws<ArgumentException>(() => links.CursorUrl(" "));
    }

    [Fact]
    public void PaginationLinksElementsWindowHandlesSmallStartMiddleEndAndZeroSideCounts()
    {
        var small = PageFactory.OffsetFrom([1], 50, OffsetPageQuery.Create(3, 10)).Links("/items");
        var smallElements = small.Elements();
        Assert.Equal(["Previous", "1", "2", "3", "4", "5", "Next"], smallElements.Select(item => item.Label));
        Assert.True(smallElements.Single(item => item.Page == 3).Active);
        Assert.Single(smallElements, item => item.Active);

        var nearStart = PageFactory.OffsetFrom([1], 200, OffsetPageQuery.Create(2, 10)).Links("/items").Elements();
        Assert.Equal(["Previous", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "...", "19", "20", "Next"], nearStart.Select(item => item.Label));

        var middle = PageFactory.OffsetFrom([1], 200, OffsetPageQuery.Create(10, 10)).Links("/items").Elements();
        Assert.Equal(["Previous", "1", "2", "...", "7", "8", "9", "10", "11", "12", "13", "...", "19", "20", "Next"], middle.Select(item => item.Label));

        var nearEnd = PageFactory.OffsetFrom([1], 200, OffsetPageQuery.Create(19, 10)).Links("/items").Elements();
        Assert.Equal(["Previous", "1", "2", "...", "11", "12", "13", "14", "15", "16", "17", "18", "19", "20", "Next"], nearEnd.Select(item => item.Label));

        var zeroSide = PageFactory.OffsetFrom([1], 90, OffsetPageQuery.Create(5, 10)).Links("/items").OnEachSide(0).Elements();
        Assert.Equal(["Previous", "1", "2", "...", "5", "...", "8", "9", "Next"], zeroSide.Select(item => item.Label));
        Assert.Null(zeroSide.First(item => item.Label == "...").Url);
    }

    private static void AssertRoundTrip<TKey>(TKey key, MessageCatalog messages)
    {
        var cursor = PageQuery.Encode(key, backward: false);
        Assert.Equal(key, PageQuery.Create(10, cursor).GetKey<TKey>(messages));
    }

    private static void Assert422(Action action) =>
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, Assert.Throws<HttpException>(action).Status);

    private sealed record DescendingKey(int Bucket, string Code) : IComparable<DescendingKey>
    {
        public int CompareTo(DescendingKey? other)
        {
            if (other is null)
                return 1;
            var cmp = Bucket.CompareTo(other.Bucket);
            return cmp != 0 ? cmp : string.CompareOrdinal(Code, other.Code);
        }
    }

    [JsonSerializable(typeof(DescendingKey))]
    private sealed partial class FeaturesCursorJsonContext : JsonSerializerContext;
}
