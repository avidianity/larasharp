using System.Net;
using System.Text.Json;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Broadcasting;

/// <summary>Runs the driver that docs/broadcasting.md shows.</summary>
public sealed class BroadcastGuideTests
{
    private const string Json = """{"card":"4111-secret"}""";
    private static readonly Secret MasterKey = new(Convert.ToBase64String(new byte[32]));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheGuideShowsTheDriverOfTheseTests()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Larasharp.slnx")))
            root = root.Parent!;
        var source = await File.ReadAllTextAsync(Path.Combine(root.FullName, "tests/Unit/Broadcasting/HttpBroadcastDriver.cs"), Token);
        var guide = await File.ReadAllTextAsync(Path.Combine(root.FullName, "docs/broadcasting.md"), Token);

        Assert.Contains(source[source.IndexOf("public sealed class", StringComparison.Ordinal)..], guide, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DriverOfTheGuideKeepsTwoTenantsApart()
    {
        string[] channels = ["orders", "a,b", "private-encrypted-orders"];
        var scope = new SettableScope();
        using var service = new RecordingService();
        using var http = new HttpClient(service) { BaseAddress = new Uri("https://events.example.com") };
        var driver = new HttpBroadcastDriver(http, MasterKey, scope);
        var manager = new BroadcastManager(driver, encrypter: new BroadcastEncrypter(MasterKey, scope));
        var secrets = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var tenant in new[] { "aa", "bb" })
        {
            scope.Current = tenant;
            await manager.BroadcastAsync(channels, "saved", new Dictionary<string, object?> { ["card"] = "4111-secret" }, "1.2", cancellationToken: Token);
            secrets[tenant] = (await driver.AuthorizeAsync("private-encrypted-orders", "1.2", cancellationToken: Token)).SharedSecret!;
        }

        Assert.NotEqual(secrets["aa"], secrets["bb"]);
        Assert.Equal(["aa", "aa", "bb", "bb"], service.Bodies.Select(static body => body.GetProperty("tenant").GetString()));
        foreach (var body in service.Bodies)
        {
            Assert.Equal("saved", body.GetProperty("event").GetString());
            Assert.Equal("1.2", body.GetProperty("socket").GetString());
            var names = body.GetProperty("channels").EnumerateArray().Select(static name => name.GetString()).ToArray();
            var data = body.GetProperty("data").GetString()!;
            if (names is ["private-encrypted-orders"])
                data = BroadcastEncrypter.Decrypt(secrets[body.GetProperty("tenant").GetString()!], data);
            else
                Assert.Equal(["orders", "a,b"], names);
            Assert.Equal(Json, data);
        }
    }

    [Fact]
    public async Task DriverOfTheGuideReturnsThePresenceData()
    {
        using var http = new HttpClient();
        var member = new Dictionary<string, object?> { ["user_id"] = "7", ["user_info"] = "Ana" };

        var result = await new HttpBroadcastDriver(http, MasterKey, new SettableScope())
            .AuthorizeAsync("presence-room", "1.2", member, Token);

        Assert.True(result.Authorized);
        Assert.Equal("""{"user_id":"7","user_info":"Ana"}""", result.ChannelData);
        Assert.Null(result.SharedSecret);
    }

    private sealed class RecordingService : HttpMessageHandler
    {
        public List<JsonElement> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(JsonElement.Parse(await request.Content!.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
