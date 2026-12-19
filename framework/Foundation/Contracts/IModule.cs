namespace Larasharp.Framework.Foundation.Contracts;

public interface IModule
{
    void Register(IServiceCollection services);
    void MapEndpoints(IEndpointRouteBuilder routes);
}
