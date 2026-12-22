using Larasharp.App.Bootstrap;
using Larasharp.Framework.Http.Controllers;
using Larasharp.Framework.Redis;
using Microsoft.AspNetCore.Mvc.Controllers;
using Xunit;

namespace Larasharp.Tests.Architecture;

public sealed class HttpArchitectureTests
{
    [Fact]
    public async Task EveryApplicationRouteBelongsToAController()
    {
        await using var app = Application.Configure().CreateWeb([]);
        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints);
        foreach (var route in routes)
        {
            var action = route.Metadata.GetMetadata<ControllerActionDescriptor>();
            Assert.NotNull(action);
            Assert.True(action.ControllerTypeInfo.IsAssignableTo(typeof(Controller)), route.DisplayName);
            Assert.NotNull(action.AttributeRouteInfo);
            Assert.NotEmpty(route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []);
        }
    }

    [Fact]
    public void HttpAndRedisPackagesRemainDecoupled()
    {
        var httpReferences = typeof(Controller).Assembly.GetReferencedAssemblies().Select(name => name.Name).ToArray();
        Assert.DoesNotContain("StackExchange.Redis", httpReferences);
        Assert.DoesNotContain("Larasharp.Queue", httpReferences);
        Assert.DoesNotContain("Larasharp.Redis", httpReferences);

        var redisReferences = typeof(RedisServiceProvider).Assembly.GetReferencedAssemblies().Select(name => name.Name).ToArray();
        Assert.DoesNotContain("Larasharp.Http", redisReferences);
    }
}
