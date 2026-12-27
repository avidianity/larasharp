using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation;
using System.Reflection;

namespace Larasharp.Framework.Database.Commands;

/// <summary>
/// Runs the migration command with the name of the class, on a connection of its own.
/// The command does not start the application, because the application may need a table that only a migration creates.
/// </summary>
internal abstract class DatabaseCommand(IServiceProvider services) : ICommand
{
    private static readonly string[] BoolFlags = ["pretend", "force", "no-history-check", "seed"];
    private static readonly string[] ValueFlags = ["step", "class"];

    public async Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var app = services.GetService<AppOptions>() ?? services.GetRequiredService<ApplicationOptions>().App;
        var database = services.GetRequiredService<DatabaseOptions>();
        var driverName = database.ResolveDriverName(services);
        services.CheckDriver<IDatabaseDriver>("DB_CONNECTION", driverName ?? "");
        var driver = services.GetRequiredKeyedService<IDatabaseDriver>(driverName!);
        var root = services.GetRequiredService<IHostEnvironment>().ContentRootPath;
        var basePath = string.IsNullOrWhiteSpace(database.BasePath) ? root : database.BasePath;
        var connection = driver.ReadCentralSettings(services, "migration", basePath);
        string result;
        try
        {
            result = await MigrationCommand.RunAsync(
                BuildArguments(CommandSignatureAttribute.Of(GetType()).Name, arguments),
                connection,
                driver,
                app.Environment,
                Path.Combine(root, "database"),
                MigrationOptions.Default with { RequireHistoryTriggers = database.RequireHistoryTriggers },
                DiscoverSeeders(services.GetRequiredService<ApplicationAssembly>().Value),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (MigrationFailure.Describe(error, driver.DescribeFailure(error, connection)) is { } reason)
        {
            throw new CommandFailedException(reason, error);
        }
        await output.WriteLineAsync(result.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    internal static string[] BuildArguments(string command, Arguments arguments) =>
    [
        command,
        .. BoolFlags.Where(arguments.Has).Select(static flag => "--" + flag),
        .. ValueFlags.Where(flag => arguments.Get(flag) is not null).Select(flag => $"--{flag}={arguments.Get(flag)}"),
    ];

    private static Dictionary<string, ISeeder> DiscoverSeeders(Assembly assembly) =>
        Discovery.Create<ISeeder>(assembly)
            .ToDictionary(seeder => seeder.GetType().Name, StringComparer.Ordinal);
}
