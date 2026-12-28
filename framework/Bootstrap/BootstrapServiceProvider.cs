using Larasharp.Framework.Bootstrap.Console.Commands;
using Larasharp.Framework.Bootstrap.Console.Commands.Configuration;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Validation.Contracts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Larasharp.Framework.Bootstrap;

public sealed class BootstrapServiceProvider(
    SettingsStore options,
    Action<Schedule>? registerSchedule = null,
    bool validateMultiServer = true) : IServiceProviderModule, ICommandProvider
{
    /// <summary>The commands of the application itself, which are also known without settings.</summary>
    public static IReadOnlyList<CommandEntry> CommandEntries { get; } =
    [
        typeof(AboutCommand),
        typeof(ConfigShowCommand),
        typeof(ConfigPublishCommand),
        typeof(LangPublishCommand),
        typeof(EnvInitCommand),
        typeof(KeyGenerateCommand),
        typeof(EnvEncryptCommand),
        typeof(EnvDecryptCommand),
        typeof(DownCommand),
        typeof(UpCommand),
        typeof(MakeMigrationCommand),
    ];

    /// <inheritdoc />
    public IReadOnlyList<CommandEntry> Commands => CommandEntries;

    public Task BootAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (validateMultiServer)
            MultiServerValidator.Validate(services, options);
        if (registerSchedule is not null && services.GetService<Schedule>() is { } schedule)
            registerSchedule(schedule);
        return Task.CompletedTask;
    }
    public void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<IDatabaseRuleChecker, DatabaseRuleChecker>();

        services.AddHttpCacheStores(options);
    }
}
