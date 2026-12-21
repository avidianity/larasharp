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

    public static TFake RegisterShared<TService, TFake>(IServiceCollection services, TFake fake)
        where TService : class
        where TFake : class, TService
    {
        ReplaceService<TService>(services, fake, _ => fake);
        return fake;
    }

    public static TFake RegisterKeyed<TService, TFake>(IServiceCollection services, string key, TFake fake)
        where TService : class
        where TFake : class, TService
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var existing = services.Where(item =>
            item.ServiceType == typeof(TService)
            && item.IsKeyedService
            && Equals(item.ServiceKey, key)).ToArray();
        foreach (var item in existing)
            services.Remove(item);
        services.AddKeyedSingleton<TService>(key, fake);
        return fake;
    }
}
