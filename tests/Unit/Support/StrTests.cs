using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Support;

public sealed class StrTests
{
    [Fact]
    public void CaseTransformsAndSluggingHandleWordsAcronymsAndDiacritics()
    {
        Assert.Equal("cafe-resume-2026", Str.Slug("Caf\u00E9 & R\u00E9sum\u00E9 2026!"));
        Assert.Equal("hello_world", Str.Slug("  Hello,   World! ", "_"));
        Assert.Equal(string.Empty, Str.Slug("!!!"));

        Assert.Equal("foo_bar", Str.Snake("fooBar"));
        Assert.Equal("html_parser", Str.Snake("HTMLParser"));
        Assert.Equal("v2_api_key", Str.Snake("v2ApiKey"));
        Assert.Equal("foo-bar-baz", Str.Kebab("foo_bar Baz"));

        Assert.Equal("FooBarBaz", Str.Studly("foo_bar-baz"));
        Assert.Equal("fooBarBaz", Str.Camel("foo_bar-baz"));
        Assert.Equal(string.Empty, Str.Camel("___"));

        Assert.Equal("Email Notification Sent", Str.Headline("EmailNotificationSent"));
        Assert.Equal("Steve Jobs", Str.Headline("steve_jobs"));
        Assert.Equal("Html Parser", Str.Headline("HTMLParser"));
    }

    [Fact]
    public void SquishLimitWordsMaskAndSubstringHelpersWorkAcrossBoundaries()
    {
        Assert.Equal("hello world from larasharp", Str.Squish("  hello \t\n  world   from\r\nlarasharp  "));
        Assert.Equal(string.Empty, Str.Squish("   \t\n  "));

        Assert.Equal("The quick...", Str.Limit("The quick brown fox", 10));
        Assert.Equal("short", Str.Limit("short", 10));
        Assert.Equal("The!", Str.Limit("The quick", 3, "!"));
        Assert.Equal("\U0001F600\U0001F601...", Str.Limit("\U0001F600\U0001F601\U0001F602", 2));
        Assert.Equal("\U0001F600\U0001F601\U0001F602", Str.Limit("\U0001F600\U0001F601\U0001F602", 3));
        Assert.Equal("a\U0001F600...", Str.Limit("a\U0001F600b", 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => Str.Limit("abc", -1));

        Assert.Equal("Perfectly balanced, as...", Str.Words("Perfectly balanced, as all things should be.", 3));
        Assert.Equal("only two", Str.Words("only two", 5));
        Assert.Equal("...", Str.Words("hello world", 0));
        Assert.Equal("   ", Str.Words("   ", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Str.Words("abc", -1));

        Assert.Equal("tay***************", Str.Mask("taylor@example.com", '*', 3));
        Assert.Equal("tay***@example.com", Str.Mask("taylor@example.com", '*', 3, 3));
        Assert.Equal("taylor@example.***", Str.Mask("taylor@example.com", '*', -3));
        Assert.Equal("***lor@example.com", Str.Mask("taylor@example.com", '*', -100, 85));
        Assert.Equal("taylor@example.com", Str.Mask("taylor@example.com", '*', -100, 10));
        Assert.Equal("******************", Str.Mask("taylor@example.com", '*', -100));
        Assert.Equal("taylor@example.com", Str.Mask("taylor@example.com", '*', 50));
        Assert.Equal("taylor@example.com", Str.Mask("taylor@example.com", '*', 2, 0));
        Assert.Equal("\U0001F600*\U0001F602", Str.Mask("\U0001F600\U0001F601\U0001F602", '*', 1, 1));
        Assert.Equal("\U0001F600\U0001F601*", Str.Mask("\U0001F600\U0001F601\U0001F602", '*', -1));
        Assert.Equal("use**@example.com", Str.Mask("user\U0001F600@example.com", '*', 3, 2));
        Assert.Equal(string.Empty, Str.Mask(string.Empty, '*', 0));

        Assert.Equal("user", Str.Before("user@example.com", "@"));
        Assert.Equal("user@example.com", Str.Before("user@example.com", "#"));
        Assert.Equal("user@example.com", Str.Before("user@example.com", ""));
        Assert.Equal("a.b", Str.BeforeLast("a.b.c", "."));
        Assert.Equal("a.b.c", Str.BeforeLast("a.b.c", "#"));
        Assert.Equal("a.b.c", Str.BeforeLast("a.b.c", ""));

        Assert.Equal("example.com", Str.After("user@example.com", "@"));
        Assert.Equal("user@example.com", Str.After("user@example.com", "#"));
        Assert.Equal("user@example.com", Str.After("user@example.com", ""));
        Assert.Equal("c", Str.AfterLast("a.b.c", "."));
        Assert.Equal("a.b.c", Str.AfterLast("a.b.c", "#"));
        Assert.Equal("a.b.c", Str.AfterLast("a.b.c", ""));

        Assert.Equal("a] [b", Str.Between("[a] [b]", "[", "]"));
        Assert.Equal("a", Str.BetweenFirst("[a] [b]", "[", "]"));
        Assert.Equal("[a]", Str.Between("[a]", "", "]"));
        Assert.Equal("[a]", Str.BetweenFirst("[a]", "[", ""));
    }

    [Fact]
    public void PredicatesAndCryptoGeneratorsValidateAndProduceExpectedFormats()
    {
        Assert.True(Str.Is("api/*", "api/v1/users"));
        Assert.True(Str.Is("a*b*c", "axxxbyyyc"));
        Assert.False(Str.Is("api/*", "web/home"));
        Assert.True(Str.Is(["web/*", "api/*"], "api/orders"));
        Assert.False(Str.Is(["web/*", "admin/*"], "api/orders"));
        Assert.True(Str.Is("*", "anything"));
        Assert.True(Str.Is("abc*", "abc"));

        var uuid = Str.Uuid();
        var uuid7 = Str.Uuid7(new DateTimeOffset(2031, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var ulid = Str.Ulid(new DateTimeOffset(2031, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var ulidNow = Str.Ulid();

        Assert.True(Str.IsUuid(uuid));
        Assert.True(Str.IsUuid(uuid7));
        Assert.True(Str.IsUuid(Str.Uuid7()));
        Assert.False(Str.IsUuid(null));
        Assert.False(Str.IsUuid("not-a-uuid"));
        Assert.False(Str.IsUuid(Guid.NewGuid().ToString("N")));

        Assert.True(Str.IsUlid(ulid));
        Assert.True(Str.IsUlid(ulidNow));
        Assert.All(ulid, static ch => Assert.False(char.IsUpper(ch)));
        Assert.All(ulidNow, static ch => Assert.False(char.IsUpper(ch)));
        Assert.False(Str.IsUlid(null));
        Assert.False(Str.IsUlid("short"));
        Assert.False(Str.IsUlid("80000000000000000000000000"));
        Assert.False(Str.IsUlid("01ARZ3NDEKTSV4RRFFQ69G5FAU"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Str.Ulid(DateTimeOffset.UnixEpoch.AddMilliseconds(-1)));

        Assert.True(Str.IsJson("{\"ok\":true}"));
        Assert.True(Str.IsJson("[1,2,3]"));
        Assert.False(Str.IsJson("{broken"));
        Assert.False(Str.IsJson(" "));
        Assert.False(Str.IsJson(null));

        Assert.True(Str.IsUrl("https://example.com/path"));
        Assert.True(Str.IsUrl("ftp://files.example.com", "ftp"));
        Assert.False(Str.IsUrl("ftp://files.example.com"));
        Assert.False(Str.IsUrl("/relative/path"));
        Assert.False(Str.IsUrl("mailto:user@example.com"));
        Assert.False(Str.IsUrl(null));

        Assert.Equal(string.Empty, Str.Random(0));
        var token = Str.Random(24);
        Assert.Equal(24, token.Length);
        Assert.All(token, c => Assert.True(char.IsAsciiLetterOrDigit(c)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Str.Random(-1));

        var password = Str.Password(20, letters: true, numbers: true, symbols: true, spaces: true);
        Assert.Equal(20, password.Length);
        Assert.Contains(password, char.IsAsciiLetterLower);
        Assert.Contains(password, char.IsAsciiLetterUpper);
        Assert.Contains(password, char.IsAsciiDigit);
        Assert.Contains(password, c => c == ' ');
        Assert.Equal(2, Str.Password(2, letters: true, numbers: true, symbols: true).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => Str.Password(0));
        Assert.Throws<ArgumentException>(() => Str.Password(8, letters: false, numbers: false, symbols: false, spaces: false));
    }
}
