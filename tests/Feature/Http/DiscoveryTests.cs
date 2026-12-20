using Larasharp.Framework.Http.Routing;
using Larasharp.Tests.Support.Http;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

[Microsoft.AspNetCore.Mvc.Controller]
public sealed class DiscoveryTests
{
    [Fact]
    public async Task StartupRejectsRoutesThatBypassControllerConventions()
    {
        await using var app = TestApi.Create(new ApplicationBuilderOptions());
        app.MapGet("/unvalidated", () => Results.NoContent());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync(TestApi.Cancellation));
        Assert.Contains("/unvalidated", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MvcControllerAttributeAloneDoesNotPublishActions()
    {
        await using var app = TestApi.Create(new ApplicationBuilderOptions
        {
            Services = TestRoutes.Controllers(typeof(DiscoveryTests), typeof(HealthController)),
        });
        var feature = new ControllerFeature();
        app.Service<ApplicationPartManager>().PopulateFeature(feature);
        Assert.Equal(typeof(HealthController), Assert.Single(feature.Controllers).AsType());
    }
}
