using Larasharp.Framework.Pagination;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Pagination;

public sealed class PaginationAuditTests
{
    [Fact]
    public void RequestPathPreservesPathBase()
    {
        var context = new DefaultHttpContext();
        context.Request.PathBase = "/tenant-api";
        context.Request.Path = "/v1/orders";
        Assert.Equal("/tenant-api/v1/orders", PaginationLinks.RequestPath(context.Request));

        var baseOnly = new DefaultHttpContext();
        baseOnly.Request.PathBase = "/tenant-api";
        Assert.Equal("/tenant-api", PaginationLinks.RequestPath(baseOnly.Request));
    }

    [Fact]
    public void IntMaxValuePageArithmeticNeverOverflowsOrInfiniteLoops()
    {
        var offsetMax = PaginationLinks.ForOffset("/items", int.MaxValue, int.MaxValue, hasMore: true);
        Assert.Null(offsetMax.NextPageUrl);
        Assert.Equal($"/items?page={int.MaxValue - 1}", offsetMax.PreviousPageUrl);

        var elements = offsetMax.Elements();
        Assert.Null(elements[^1].Page);
        Assert.Null(elements[^1].Url);
        Assert.Contains(elements, item => item.Page == int.MaxValue && item.Active);

        var hugeWindow = PaginationLinks.ForOffset("/items", 3, 5, hasMore: true).OnEachSide(int.MaxValue / 2);
        var hugeWindowElements = hugeWindow.Elements();
        Assert.Equal(["Previous", "1", "2", "3", "4", "5", "Next"], hugeWindowElements.Select(item => item.Label));

        var maxSideWindow = PaginationLinks.ForOffset("/items", 3, 5, hasMore: true).OnEachSide(int.MaxValue);
        Assert.Equal(["Previous", "1", "2", "3", "4", "5", "Next"], maxSideWindow.Elements().Select(item => item.Label));

        var startMaxLast = PaginationLinks.ForOffset("/items", 1, int.MaxValue, hasMore: true).Elements();
        Assert.Contains(startMaxLast, item => item.Page == int.MaxValue);

        var midMaxLast = PaginationLinks.ForOffset("/items", int.MaxValue / 2, int.MaxValue, hasMore: true).Elements();
        Assert.Contains(midMaxLast, item => item.Page == int.MaxValue / 2 && item.Active);
        Assert.Contains(midMaxLast, item => item.Page == int.MaxValue);

        var range = offsetMax.GetUrlRange(int.MaxValue - 1, int.MaxValue);
        Assert.Equal(2, range.Count);
        Assert.Equal($"/items?page={int.MaxValue}", range[int.MaxValue]);

        var simpleMax = PaginationLinks.ForSimple("/items", int.MaxValue, hasMore: true);
        Assert.Null(simpleMax.NextPageUrl);
        Assert.Null(simpleMax.Elements()[^1].Page);
    }

    [Fact]
    public void CursorCodecRejectsValueTupleAndRoundTripsNullableScalarCursors()
    {
        Assert.Throws<NotSupportedException>(() => CursorCodec.Encode((1, "a"), backward: false));
        Assert.Throws<NotSupportedException>(() => CursorCodec.Encode<(int, string)?>((1, "a"), backward: false));

        using var objDoc = JsonDocument.Parse("{}");
        Assert.Throws<NotSupportedException>(() => CursorCodec.Deserialize<(int, string)>(objDoc.RootElement));
        Assert.Throws<NotSupportedException>(() => CursorCodec.Deserialize<(int, string)?>(objDoc.RootElement));

        var intCursor = CursorCodec.Encode<int?>(42, backward: false);
        var decodedInt = CursorCodec.Decode(intCursor);
        Assert.NotNull(decodedInt);
        Assert.Equal(42, CursorCodec.Deserialize<int?>(decodedInt.Value.Key));

        var guid = Guid.NewGuid();
        var guidCursor = CursorCodec.Encode<Guid?>(guid, backward: true);
        var decodedGuid = CursorCodec.Decode(guidCursor);
        Assert.NotNull(decodedGuid);
        Assert.Equal(guid, CursorCodec.Deserialize<Guid?>(decodedGuid.Value.Key));

        var date = new DateOnly(2026, 6, 15);
        var dateCursor = CursorCodec.Encode<DateOnly?>(date, backward: false);
        var decodedDate = CursorCodec.Decode(dateCursor);
        Assert.NotNull(decodedDate);
        Assert.Equal(date, CursorCodec.Deserialize<DateOnly?>(decodedDate.Value.Key));

        using var nullDoc = JsonDocument.Parse("null");
        Assert.Null(CursorCodec.Deserialize<int?>(nullDoc.RootElement));
    }
}
