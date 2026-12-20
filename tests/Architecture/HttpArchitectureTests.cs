using Larasharp.App.Bootstrap;
using Larasharp.Framework.Http.Controllers;
using Microsoft.AspNetCore.Mvc.Controllers;
using Xunit;

namespace Larasharp.Tests.Architecture;

public sealed class HttpArchitectureTests
{
    [Fact]
    public async Task EveryApplicationRouteBelongsToAController()
    {
        await using var app = Application.Create([]);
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
}
