namespace Larasharp.Framework.Foundation.Contracts;

public interface IModule : IServiceProviderModule
{
    void MapEndpoints(IEndpointRouteBuilder routes);
}
