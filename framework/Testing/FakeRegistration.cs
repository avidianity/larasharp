namespace Larasharp.Framework.Testing;

internal static class FakeRegistration
{
    public static void ReplaceService<TService>(
        IServiceCollection services,
        TService fallback,
        Func<object?, TService> keyedFactory)
        where TService : class
    {
        ArgumentNullException.ThrowIfNull(services);
        var existing = services.Where(item => item.ServiceType == typeof(TService)).ToArray();
        foreach (var item in existing)
            services.Remove(item);
        foreach (var key in existing.Where(item => item.IsKeyedService).Select(item => item.ServiceKey).Distinct())
            services.AddKeyedSingleton(key, (_, name) => keyedFactory(name));
        services.AddSingleton(fallback);
    }
}
