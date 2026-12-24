using Larasharp.Framework.Database.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Database;

/// <summary>Extension methods for registering custom SQL translation targets.</summary>
public static class SqlTranslationServiceExtensions
{
    /// <summary>Registers a custom <see cref="ISqlTranslationTarget"/> implementation.</summary>
    public static IServiceCollection AddSqlTranslationTarget<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TTarget>(
        this IServiceCollection services)
        where TTarget : class, ISqlTranslationTarget
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISqlTranslationTarget, TTarget>());
        return services;
    }

    /// <summary>Registers a custom <see cref="ISqlTranslationTarget"/> instance.</summary>
    public static IServiceCollection AddSqlTranslationTarget(this IServiceCollection services, ISqlTranslationTarget target)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(target);
        services.AddSingleton(target);
        return services;
    }
}
