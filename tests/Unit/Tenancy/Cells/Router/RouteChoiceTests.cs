using Larasharp.Framework.Authentication;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Router;
using Larasharp.Tests.Support.Tenancy;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Router;

/// <summary>Chooses a cell from the parts of a request. The integration tests prove that the application chooses the same tenant.</summary>
public sealed class RouteChoiceTests
{
    private const string Shared = "api.example.com";
    private const string Header = "X-Customer";
    private const string Preflight = "Access-Control-Request-Method";
    private static readonly Guid A = Guid.Parse("0197a000-0000-7000-8000-00000000000a");
    private static readonly Guid B = Guid.Parse("0197a000-0000-7000-8000-00000000000b");
    private static readonly Guid Closed = Guid.Parse("0197a000-0000-7000-8000-00000000000c");
    private static readonly Guid Waiting = Guid.Parse("0197a000-0000-7000-8000-00000000000d");
    private static readonly string KeyOfB = "tk_" + new string('b', 40);
    private static readonly string KeyOfA = "tk_" + new string('a', 40);

    /// <summary>The host, the path, one header or none, and the cell or the status of the refusal.</summary>
    public static TheoryData<string, string, string, string, string> Requests => new()
    {
        { "admin.example.com", "/", Header, "bb", "default" },
        { "aa.example.com", "/", "", "", "a" },
        { "AA.example.com.:8080", "/", "", "", "a" },
        { "closed.example.com", "/", "", "", "b" },
        { "waiting.example.com", "/", "", "", "default" },
        { "other.example.com", "/", "", "", "404" },
        { "other.example.com", "/", Header, "bb", "404" },
        { "", "/", "", "", "404" },
        { "aa.example.com:65535", "/", "", "", "a" },
        { "aa.example.com:99999", "/", "", "", "400" },
        { "admin.example.com:99999", "/", "", "", "400" },
        { "aa.example.com/evil", "/", "", "", "400" },
        { "aa.example.com?a=1", "/", "", "", "400" },
        { "aa.example.com#frag", "/", "", "", "400" },
        { "admin.example.com/evil", "/", "", "", "400" },
        { "[::1]:8080", "/", "", "", "404" },
        { "aa.example.com", "/", Header, "bb", "400" },
        { "aa.example.com", "/", Header, "aa", "a" },
        // Only the hostname counts on the host of a tenant, as in the application.
        { "aa.example.com", "/", "Origin", "https://bb.example.com", "a" },
        { "aa.example.com", "/webhooks/" + KeyOfB, "", "", "a" },
        { "aa.example.com", "/", "Authorization", "Bearer " + TokenOf(B), "a" },
        { Shared, "/", "", "", "default" },
        { Shared, "/", "Authorization", "Bearer " + TokenOf(B), "b" },
        { Shared, "/", "Authorization", "Bearer " + TokenOf(B, place: null), "b" },
        { Shared, "/", "Authorization", "Bearer " + TokenOf(Guid.Empty), "default" },
        { Shared, "/", "Authorization", "Bearer a.b.c", "default" },
        { Shared, "/", "Origin", "https://bb.example.com", "b" },
        { Shared, "/", "Origin", "https://closed.example.com", "default" },
        { Shared, "/", "Origin", "null", "default" },
        { Shared, "/", Header, "bb", "b" },
        { Shared, "/", Header, "aa,bb", "default" },
        { Shared, "/", Header, "nobody", "default" },
        { Shared, "/webhooks/" + KeyOfB, "", "", "b" },
        { Shared, "/app/" + KeyOfB, "", "", "b" },
        { Shared, "/webhooks/tk_" + new string('0', 40), "", "", "default" },
        { Shared, "/x/" + KeyOfA + "/" + KeyOfB, "", "", "default" },
        { Shared, "/webhooks/" + KeyOfB, Header, "aa", "400" },
        { Shared, "/webhooks/" + KeyOfB, "Origin", "https://bb.example.com", "b" },
        { Shared, LinkOf(B), "", "", "b" },
        { Shared, LinkOf(B), "Authorization", "Bearer " + TokenOf(A), "400" },
        { Shared, LinkOf(B), Preflight, "GET", "default" },
    };

    [Theory]
    [MemberData(nameof(Requests))]
    public void EachRequestHasOneCell(string host, string path, string header, string value, string expected) =>
        Assert.Equal(expected, Find(Map(), new Asked(host, path, header, value), ("TENANCY_SHARED_HOSTS", Shared)));

    /// <summary>The cell gets repeated headers as one text, and can read another tenant in it.</summary>
    [Theory]
    [InlineData("Origin", "https://bb.example.com/", "x")]
    [InlineData("Origin", "https://bb.example.com", "https://bb.example.com")]
    [InlineData("Authorization", "Bearer a.b.c", "Bearer a.b.c")]
    [InlineData(Header, "bb", "bb")]
    public void RepeatedSourceIsRefused(string header, string first, string second) =>
        Assert.Equal("400", Find(Map(), new Asked(Shared, "/", header, new([first, second])), ("TENANCY_SHARED_HOSTS", Shared)));

    /// <summary>Without shared hosts, the header can name the tenant on every host.</summary>
    [Theory]
    [InlineData("other.example.com", "bb", "b")]
    [InlineData("other.example.com", "nobody", "404")]
    [InlineData("aa.example.com", "bb", "400")]
    public void HeaderCountsOnEveryHostWithoutSharedOnes(string host, string code, string expected) =>
        Assert.Equal(expected, Find(Map(), new Asked(host, "/", Header, code)));

    [Fact]
    public void WithoutAnActiveCellRequestsWithoutATenantWait()
    {
        var revision = Guid.NewGuid();
        var map = RouteMap.From([new RouteRow("revision", revision, null, string.Empty, false)])!;

        Assert.Equal(revision, map.Revision);
        Assert.Equal("503", Find(map, new Asked("admin.example.com", "/", "", "")));
        Assert.Null(RouteMap.From([]));
    }

    [Theory]
    [InlineData("https://admin.example.com")]
    [InlineData("https://api.example.com")]
    public void ReservedHostInTenantHostnamesIsIgnoredForOrigin(string origin)
    {
        var (first, main) = (Guid.NewGuid(), Guid.NewGuid());
        var map = RouteMap.From(
        [
            new RouteRow("hostname", A, null, "admin.example.com", false),
            new RouteRow("hostname", A, null, Shared, false),
            new RouteRow("tenant", A, first, "aa", false),
            new RouteRow("cell", first, null, "http://a/", false),
            new RouteRow("cell", main, null, "http://default", true),
            new RouteRow("revision", Guid.NewGuid(), null, string.Empty, false),
        ])!;

        Assert.Equal("default", Find(map, new Asked(Shared, "/", "Origin", origin), ("TENANCY_SHARED_HOSTS", Shared)));
    }

    private static string Find(RouteMap map, Asked asked, params (string Name, string Value)[] settings)
    {
        var context = new DefaultHttpContext();
        var address = new Uri("https://any.example.com" + asked.Path);
        context.Request.Method = asked.Header == Preflight ? "OPTIONS" : "GET";
        context.Request.Host = new HostString(asked.Host);
        context.Request.Path = PathString.FromUriComponent(address);
        context.Request.QueryString = QueryString.FromUriComponent(address);
        if (asked.Header.Length > 0)
            context.Request.Headers[asked.Header] = asked.Value;
        var rules = RouterApp.SettingsWith(
        [
            ("TENANCY_CENTRAL_HOSTS", "admin.example.com"), ("TENANCY_HEADER", Header), ("FILESYSTEM_URL", "https://files.example.com/files/"), .. settings,
        ]);

        var route = new RouteChoice(rules).Find(context.Request, map);
        return route.Address?.Replace("http://", string.Empty, StringComparison.Ordinal) ?? route.Refusal.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static RouteMap Map()
    {
        var (first, second, main) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        return RouteMap.From(
        [
            // The rows of a query can come in any order.
            new RouteRow("key", B, null, KeyOfB, false),
            new RouteRow("key", A, null, KeyOfA, false),
            new RouteRow("hostname", A, null, "aa.example.com", false),
            new RouteRow("hostname", B, null, "bb.example.com", false),
            new RouteRow("hostname", Closed, null, "closed.example.com", false),
            new RouteRow("hostname", Waiting, null, "waiting.example.com", false),
            new RouteRow("tenant", A, first, "aa", false),
            new RouteRow("tenant", B, second, "bb", false),
            new RouteRow("tenant", Closed, second, "closed", true),
            new RouteRow("tenant", Waiting, null, "waiting", false),
            new RouteRow("cell", first, null, "http://a/", false),
            new RouteRow("cell", second, null, "http://b", false),
            new RouteRow("cell", main, null, "http://default", true),
            new RouteRow("revision", Guid.NewGuid(), null, string.Empty, false),
        ])!;
    }

    private static string TokenOf(Guid tenant, string? place = "database") =>
        new JwtTokenService(new JwtOptions { SigningKey = JwtSigningKey.FromSymmetric(new Secret(new string('k', 48))) }, isolation: new Scope(tenant.ToString("D"))) { RevocationPlace = place }
            .CreateToken(new Dictionary<string, object?> { ["sub"] = "7" });

    /// <summary>The router reads no signature, because the cell checks it.</summary>
    private static string LinkOf(Guid tenant) => $"/files/~iso/{IsolationKey.Encode(tenant.ToString("D"))}/a.txt?signature=0";

    private sealed record Asked(string Host, string Path, string Header, StringValues Value);

    private sealed record Scope(string? Current) : IIsolationScope
    {
        public Func<Func<Task>, Task> Capture() => static work => work();
    }
}
