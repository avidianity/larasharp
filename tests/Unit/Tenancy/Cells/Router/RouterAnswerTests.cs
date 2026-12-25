using Larasharp.Framework.Tenancy;
using Larasharp.Tests.Support.Http;
using Larasharp.Tests.Support.Tenancy;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Router;

/// <summary>Checks the answers that the router gives itself, when no cell can answer.</summary>
public sealed class RouterAnswerTests
{
    private const string Host = "aa.example.com";
    private const string Unavailable = "The service is not available at the moment. Try again soon.";
    private const string NoAnswer = "The application does not answer.";

    public static bool IsMac => OperatingSystem.IsMacOS();

    [Fact]
    public async Task UnknownHostnameGetsAShortText()
    {
        var router = await RouterApp.ServeAsync(new Uri("http://127.0.0.1:1")).ConfigureAwait(true);
        await using var lifetime = router.ConfigureAwait(true);

        using var response = await router.SendAsync("GET", "other.example.com", "/").ConfigureAwait(true);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("text/plain; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.False(response.Headers.Contains("Server"));
        Assert.Equal("This address is unknown.", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(true));
    }

    [Fact]
    public async Task CellThatRefusesConnectionsGives502()
    {
        var router = await RouterApp.ServeAsync(new Uri("http://127.0.0.1:1")).ConfigureAwait(true);
        await using var lifetime = router.ConfigureAwait(true);

        using var response = await router.SendAsync("GET", Host, "/").ConfigureAwait(true);

        Assert.Equal("text/plain; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Equal((502, NoAnswer), await router.GetAsync(Host, "/").ConfigureAwait(true));
    }

    /// <summary>The queue of the listener is full, so the system drops new connections, as a dead machine does.</summary>
    [Fact(SkipWhen = nameof(IsMac), Skip = "macOS resets the connections that do not fit in the queue, instead of dropping them")]
    public async Task ConnectionThatNobodyTakesEndsAfterTwoSeconds()
    {
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(0);
        using var waiting = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await waiting.ConnectAsync(listener.LocalEndPoint!, TestContext.Current.CancellationToken).ConfigureAwait(true);
        var router = await RouterApp.ServeAsync(new Uri($"http://{listener.LocalEndPoint}")).ConfigureAwait(true);
        await using var lifetime = router.ConfigureAwait(true);
        var startedAt = TimeProvider.System.GetTimestamp();

        Assert.Equal((502, NoAnswer), await router.GetAsync(Host, "/").ConfigureAwait(true));

        Assert.InRange(TimeProvider.System.GetElapsedTime(startedAt), TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task RouterWithoutUsableRoutesAnswers503()
    {
        var time = new ManualTime();
        var cell = await TestCell.StartAsync(static context => context.Response.WriteAsync("cell")).ConfigureAwait(true);
        await using var cellLifetime = cell.ConfigureAwait(true);
        var router = await RouterApp.StartAsync(time).ConfigureAwait(true);
        await using var lifetime = router.ConfigureAwait(true);
        await AssertUnavailableAsync(router).ConfigureAwait(true);

        router.Serve(cell.Address);
        Assert.Equal((200, "cell"), await router.GetAsync(Host, "/").ConfigureAwait(true));
        Assert.Equal((200, "OK"), await router.GetAsync("127.0.0.1", "/health/ready").ConfigureAwait(true));

        time.Advance(TimeSpan.FromSeconds(14.9));
        Assert.Equal((200, "cell"), await router.GetAsync(Host, "/").ConfigureAwait(true));

        time.Advance(TimeSpan.FromSeconds(0.1));
        await AssertUnavailableAsync(router).ConfigureAwait(true);

        router.Serve(cell.Address);
        Assert.Equal((200, "cell"), await router.GetAsync(Host, "/").ConfigureAwait(true));
    }

    [Fact]
    public async Task HealthOfAKnownHostComesFromTheCell()
    {
        var cell = await TestCell.StartAsync(static context => context.Response.WriteAsync("cell")).ConfigureAwait(true);
        await using var cellLifetime = cell.ConfigureAwait(true);
        var router = await RouterApp.ServeAsync(cell.Address, ("TENANCY_CENTRAL_HOSTS", "admin.example.com")).ConfigureAwait(true);
        await using var lifetime = router.ConfigureAwait(true);

        Assert.Equal((200, "cell"), await router.GetAsync(Host, "/health/ready").ConfigureAwait(true));
        Assert.Equal((200, "cell"), await router.GetAsync("admin.example.com", "/health/live").ConfigureAwait(true));
        Assert.Equal((200, "OK"), await router.GetAsync("10.0.0.7", "/health/live").ConfigureAwait(true));
    }

    /// <summary>The address of a file link contains its signature.</summary>
    [Theory]
    [InlineData("Yarp.ReverseProxy.Forwarder.HttpForwarder")]
    [InlineData("Microsoft.AspNetCore.Hosting.Diagnostics")]
    public async Task LogContainsProblemsButNoAddresses(string category)
    {
        var services = new ServiceCollection();
        services.AddLogging(static logging => logging.AddConsole().SetMinimumLevel(LogLevel.Trace));
        CellsRouterTenancyServiceProvider.Register(services, RouterApp.SettingsWith());
        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(true);

        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger(category);

        Assert.Equal((false, true), (logger.IsEnabled(LogLevel.Information), logger.IsEnabled(LogLevel.Warning)));
    }

    [Fact]
    public async Task MissingProviderIsNamed()
    {
        var web = WebApplication.CreateSlimBuilder().Build();
        await using var lifetime = web.ConfigureAwait(true);

        var error = Assert.Throws<InvalidOperationException>(() => web.MapCellRouter());

        Assert.Contains(nameof(CellsRouterTenancyServiceProvider), error.Message, StringComparison.Ordinal);
    }

    private static async Task AssertUnavailableAsync(RouterApp router)
    {
        using var response = await router.SendAsync("GET", Host, "/").ConfigureAwait(true);
        Assert.Equal(5, response.Headers.RetryAfter?.Delta?.TotalSeconds);
        Assert.Equal((503, Unavailable), await router.GetAsync(Host, "/").ConfigureAwait(true));
        Assert.Equal((503, Unavailable), await router.GetAsync("127.0.0.1", "/health/ready").ConfigureAwait(true));
        Assert.Equal((200, "OK"), await router.GetAsync("127.0.0.1", "/health/live").ConfigureAwait(true));
    }
}
