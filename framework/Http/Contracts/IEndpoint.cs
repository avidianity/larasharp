namespace Larasharp.Framework.Http.Contracts;

public interface IEndpoint
{
    void Register(IServiceCollection services);
    void Map(RouteGroupBuilder routes);
}
