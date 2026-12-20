using Larasharp.Framework.Cache.Contracts;
namespace Larasharp.Framework.Cache;

public static class CacheDriverExtensions
{
    public static IServiceCollection AddCacheDriver<T>(this IServiceCollection services, string name)
        where T : class, ICacheDriver
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return services.AddKeyedSingleton<ICacheDriver, T>(name);
    }
}
