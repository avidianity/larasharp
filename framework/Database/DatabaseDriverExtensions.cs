using Larasharp.Framework.Database.Contracts;

namespace Larasharp.Framework.Database;

/// <summary>Service registration helpers for custom <see cref="IDatabaseDriver"/> implementations.</summary>
public static class DatabaseDriverExtensions
{
    public static IServiceCollection AddDatabaseDriver<TDriver>(this IServiceCollection services, string name)
        where TDriver : class, IDatabaseDriver
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        services.AddKeyedSingleton<IDatabaseDriver, TDriver>(name);
        return services;
    }
}
