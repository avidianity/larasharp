using Larasharp.Host.Bootstrap;
using Larasharp.Platform.Support;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class HostTests
{
    [Fact(DisplayName = "LS-001__health")]
    public async Task HealthReturnsTheRunningVersion()
    {
        await using var app = Api.Create([]);
        app.Urls.Add("http://127.0.0.1:0");
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var health = await client.GetFromJsonAsync<Health>("/health", TestContext.Current.CancellationToken);
        Assert.NotNull(health);
        Assert.Equal("ok", health.Status);
        Assert.Equal(typeof(Api).Assembly.GetName().Version!.ToString(3), health.Version);
        using var missing = await client.GetAsync(new Uri("/missing", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }
}
