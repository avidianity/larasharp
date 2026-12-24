using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database.Contracts;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Database;

/// <summary>Service registration helpers for custom <see cref="IDatabaseDriver"/> implementations.</summary>
public static class DatabaseDriverExtensions
{
    public static IServiceCollection AddDatabaseDriver<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TDriver>(
        this IServiceCollection services,
        string name)
        where TDriver : class, IDatabaseDriver
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        services.AddKeyedSingleton<IDatabaseDriver, TDriver>(DatabaseOptions.NormalizeDriver(name));
        return services;
    }
}
