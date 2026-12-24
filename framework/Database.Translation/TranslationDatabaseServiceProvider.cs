using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database.Commands;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Targets;
using Larasharp.Framework.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Database;

/// <summary>Registers the SQL translator, built-in targets, and the <c>sql:translate</c> command.</summary>
public sealed class TranslationDatabaseServiceProvider(Action<SqlTranslationOptions>? configure = null)
    : IServiceProviderModule, ICommandProvider
{
    /// <inheritdoc />
    public IReadOnlyList<Type> Commands { get; } = [typeof(SqlTranslateCommand)];

    /// <inheritdoc />
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton(_ =>
        {
            var options = new SqlTranslationOptions();
            configure?.Invoke(options);
            return options;
        });
        services.TryAddSingleton(provider => provider.GetRequiredService<SqlTranslationOptions>().Sqlite);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISqlTranslationTarget, SqliteTranslationTarget>());
        services.TryAddSingleton<SqlTranslator>();
        services.AddScoped<SqlTranslateCommand>();
    }
}
