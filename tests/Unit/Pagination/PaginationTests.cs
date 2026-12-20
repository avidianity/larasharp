using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Pagination;
using Larasharp.Tests.Support.Http;
using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Pagination;

public sealed class PaginationTests
{
    [Fact]
    public async Task StringKeysDefaultToOrdinalOrderUnderEnUsCulture()
    {
        await using var app = TestApi.Create();
        var messages = app.Service<MessageCatalog>();
        var items = new[] { "B", "a" };
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            var first = PageFactory.Of(items, value => value, ParseQuery(app.Services, "per_page=1"), messages);
            Assert.Equal(["B"], first.Data);
            Assert.NotNull(first.Meta.NextCursor);
            var second = PageFactory.Of(items, value => value, ParseQuery(app.Services, "per_page=1&cursor=" + first.Meta.NextCursor), messages);
            Assert.Equal(["a"], second.Data);
            Assert.Null(second.Meta.NextCursor);
            Assert.NotNull(second.Meta.PrevCursor);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task SupportsCustomComparerOverload()
    {
        await using var app = TestApi.Create();
        var messages = app.Service<MessageCatalog>();
        var items = new[] { "a", "B", "c" };
        var first = PageFactory.Of(items, value => value, ParseQuery(app.Services, "per_page=1"), messages, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["a"], first.Data);
        var second = PageFactory.Of(items, value => value, ParseQuery(app.Services, "per_page=1&cursor=" + first.Meta.NextCursor), messages, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["B"], second.Data);
        var third = PageFactory.Of(items, value => value, ParseQuery(app.Services, "per_page=1&cursor=" + second.Meta.NextCursor), messages, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["c"], third.Data);
        Assert.Null(third.Meta.NextCursor);
    }

    [Fact]
    public async Task ReportsBothPerPageAndCursorErrorsTogether()
    {
        await using var app = TestApi.Create();
        var error = Assert.Throws<HttpException>(() => ParseQuery(app.Services, "per_page=0&cursor=not-a-cursor!"));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, error.Status);
        Assert.True(error.Errors.ContainsKey(PageQuery.PerPageField));
        Assert.True(error.Errors.ContainsKey(PageQuery.CursorField));
    }

    [Fact]
    public async Task BackwardPaginationReachingFirstPageClearsPrevCursor()
    {
        await using var app = TestApi.Create();
        var messages = app.Service<MessageCatalog>();
        var items = new[] { 1, 2, 3, 4 };
        var cursor = PageQuery.Encode(3, backward: true);
        var page = PageFactory.Of(items, value => value, ParseQuery(app.Services, "per_page=2&cursor=" + cursor), messages);
        Assert.Equal([1, 2], page.Data);
        Assert.Null(page.Meta.PrevCursor);
        Assert.NotNull(page.Meta.NextCursor);
    }

    [Fact]
    public async Task CursorsPastEndOrBeforeStartReturnEmptyPage()
    {
        await using var app = TestApi.Create();
        var messages = app.Service<MessageCatalog>();
        var items = new[] { 10, 20, 30 };
        var pastEnd = PageFactory.Of(items, value => value, ParseQuery(app.Services, "per_page=2&cursor=" + PageQuery.Encode(30, backward: false)), messages);
        Assert.Empty(pastEnd.Data);
        Assert.Null(pastEnd.Meta.NextCursor);
        Assert.Null(pastEnd.Meta.PrevCursor);
        var beforeStart = PageFactory.Of(items, value => value, ParseQuery(app.Services, "per_page=2&cursor=" + PageQuery.Encode(10, backward: true)), messages);
        Assert.Empty(beforeStart.Data);
        Assert.Null(beforeStart.Meta.NextCursor);
        Assert.Null(beforeStart.Meta.PrevCursor);
    }

    [Fact]
    public async Task OfRejectsNullMessagesOnFirstPage()
    {
        await using var app = TestApi.Create();
        var query = ParseQuery(app.Services, "per_page=1");
        Assert.Throws<ArgumentNullException>("messages", () => PageFactory.Of([1, 2], value => value, query, null!));
    }

    [Fact]
    public void EncodeRejectsCursorExceedingMaxLength() =>
        Assert.Throws<ArgumentOutOfRangeException>("key", () =>
            PageQuery.Encode(new string('a', PageQuery.MaxCursorLength), backward: false));

    [Fact]
    public async Task RejectsDuplicatePerPageAndCursorQueryParameters()
    {
        await using var app = TestApi.Create();
        var perPageError = Assert.Throws<HttpException>(() => ParseQuery(app.Services, "per_page=1&per_page=2"));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, perPageError.Status);
        Assert.True(perPageError.Errors.ContainsKey(PageQuery.PerPageField));

        var cursor = PageQuery.Encode(1, backward: false);
        var cursorError = Assert.Throws<HttpException>(() => ParseQuery(app.Services, $"cursor={cursor}&cursor={cursor}"));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, cursorError.Status);
        Assert.True(cursorError.Errors.ContainsKey(PageQuery.CursorField));
    }

    [Theory]
    [InlineData("{\"after\":1,\"after\":2}")]
    [InlineData("{\"after\":null}")]
    public async Task RejectsDuplicateJsonPropertiesAndNullCursorValue(string json)
    {
        await using var app = TestApi.Create();
        var encoded = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json));
        var error = Assert.Throws<HttpException>(() => ParseQuery(app.Services, "cursor=" + encoded));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, error.Status);
        Assert.True(error.Errors.ContainsKey(PageQuery.CursorField));
    }

    [Fact]
    public async Task RejectsCursorKeyTypeMismatch()
    {
        await using var app = TestApi.Create();
        var messages = app.Service<MessageCatalog>();
        var query = ParseQuery(app.Services, "per_page=2&cursor=" + PageQuery.Encode("not-an-int", backward: false));
        var error = Assert.Throws<HttpException>(() => PageFactory.Of([1, 2, 3], value => value, query, messages));
        Assert.Equal(StatusCodes.Status422UnprocessableEntity, error.Status);
        Assert.True(error.Errors.ContainsKey(PageQuery.CursorField));
    }

    private static PageQuery ParseQuery(IServiceProvider services, string query)
    {
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.QueryString = new QueryString("?" + query);
        return PageQuery.Parse(context);
    }
}
