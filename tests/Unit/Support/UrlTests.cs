using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Support;

public sealed class UrlTests
{
    [Fact]
    public void ParsesManipulatesAndComparesUrlsImmutably()
    {
        var original = Url.Of("https://example.com:443/api/v1/orders?tag=a&tag=b&page=1#top");

        Assert.Equal("https", original.Scheme);
        Assert.Equal("example.com", original.Host);
        Assert.Null(original.Port);
        Assert.Equal("/api/v1/orders", original.Path);
        Assert.Equal(["api", "v1", "orders"], original.PathSegments);
        Assert.Equal("top", original.Fragment);
        Assert.Equal("a", original.QueryParameter("tag"));
        Assert.Equal(["a", "b"], original.Query["tag"]);
        Assert.Null(original.QueryParameter("missing"));

        var updated = original
            .WithScheme("http")
            .WithHost("api.local")
            .WithPort(8080)
            .WithPath("items/42")
            .WithQuery("page", "2")
            .WithQuery([new KeyValuePair<string, string?>("tag", null), new KeyValuePair<string, string?>("sort", "asc")])
            .WithQueryIfMissing("sort", "desc")
            .WithQueryIfMissing("filter", "open")
            .WithoutQuery("page")
            .WithFragment("#details");

        Assert.Equal("https://example.com/api/v1/orders?tag=a&tag=b&page=1#top", original.ToString());
        Assert.Equal("http://api.local:8080/items/42?sort=asc&filter=open#details", updated.ToString());
        Assert.Equal(8080, updated.Port);
        Assert.Equal(new Uri("http://api.local:8080/items/42?sort=asc&filter=open#details"), updated.ToUri());

        var replaced = updated
            .WithPort(80)
            .WithPath(string.Empty)
            .ReplaceQuery([new KeyValuePair<string, string>("q", "hello world")])
            .WithFragment(null);

        Assert.Null(replaced.Port);
        Assert.Equal("http://api.local/?q=hello%20world", replaced.ToString());

        var copy = Url.Of(replaced.ToUri());
        Assert.True(replaced == copy);
        Assert.False(replaced != copy);
        Assert.True(replaced.Equals((object)copy));
        Assert.False(replaced.Equals((object)"http://api.local/?q=hello%20world"));
        Assert.False(replaced.Equals((Url?)null));
        Assert.True((Url?)null == (Url?)null);
        Assert.False((Url?)null == replaced);
        Assert.Equal(replaced.GetHashCode(), copy.GetHashCode());
    }

    [Fact]
    public void ValidatesInvalidUrlsAndArguments()
    {
        var url = Url.Of("https://example.com/items");

        Assert.Throws<ArgumentNullException>(() => Url.Of((string)null!));
        Assert.Throws<ArgumentNullException>(() => Url.Of((Uri)null!));
        Assert.Throws<FormatException>(() => Url.Of("/relative/path"));
        Assert.Throws<FormatException>(() => Url.Of("not-a-url"));
        Assert.Throws<FormatException>(() => Url.Of("mailto:user@example.com"));
        Assert.Throws<ArgumentException>(() => Url.Of(new Uri("/relative/path", UriKind.Relative)));
        Assert.Throws<ArgumentException>(() => Url.Of(new Uri("mailto:user@example.com")));
        Assert.Throws<ArgumentOutOfRangeException>(() => url.WithPort(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => url.WithPort(70000));
        Assert.Throws<ArgumentException>(() => url.WithScheme(" "));
        Assert.Throws<ArgumentException>(() => url.WithHost(" "));
        Assert.Throws<ArgumentException>(() => url.WithQuery("", "1"));
        Assert.Throws<ArgumentNullException>(() => url.QueryParameter(null!));
    }
}
