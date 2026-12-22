using Larasharp.App.Console.Commands.Logging;
using Larasharp.App.Console.Commands.Events;
using Larasharp.App.Console.Commands.Cache;
using Larasharp.App.Console.Commands.Configuration;
using Larasharp.App.Console.Commands.Database;
using Larasharp.App.Console.Commands.Scheduling;
using Larasharp.App.Console.Commands.Queue;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Npgsql;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using StackExchange.Redis;

namespace Larasharp.App.Console.Commands;

internal static class RuntimeCommands
{
    private static readonly Dictionary<string, string> Messages =
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "lang", "en", "runtime.txt"))
            .Select(row => row.Split(' ', 2)).ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);

    internal static string Message(string name) => Messages[name];

    internal static void Register(CommandRegistry line, string root, bool source = true)
    {
        foreach (var command in BuiltIns(root).Where(command => source || command is not (EnvInitCommand or MakeMigrationCommand)))
            line.Register(command.Signature, command.Description, context => RunWithExitCodeAsync(async () =>
            {
                await command.HandleAsync(context.Arguments, context.Output.Writer, context.CancellationToken).ConfigureAwait(false);
                return CommandExitCodes.Success;
            }));

        foreach (var type in new ConsoleServiceProvider(typeof(RuntimeCommands).Assembly).CommandTypes)
        {
            var attribute = type.GetCustomAttribute<CommandSignatureAttribute>()!;
            var options = new CommandOptions(attribute.Aliases, attribute.Hidden, typeof(IIsolatableCommand).IsAssignableFrom(type));
            line.Register(attribute.Signature, attribute.Description, context => RunWithExitCodeAsync(() =>
                ConsoleHost.RunAsync(root, (services, token) => InvokeDiscoveredAsync(type, context, services, token), context.CancellationToken)),
                options);
        }
    }

    private static Task<int> InvokeDiscoveredAsync(
        Type type, ConsoleContext context, IServiceProvider services, CancellationToken token)
    {
        var instance = (ICommand)services.GetRequiredService(type);
        var scopedContext = new ConsoleContext(context.Arguments, context.Output, context.Input, context.RawArguments, services, token);
        var runner = services.GetRequiredService<ConsoleCommandRunner>();
        return runner.ExecuteParsedAsync(instance, scopedContext, token);
    }

    private static RuntimeCommand[] BuiltIns(string root) =>
    [
        new AboutCommand(root), new ConfigShowCommand(root), new EnvInitCommand(root),
        new KeyGenerateCommand(root), new EnvEncryptCommand(root), new EnvDecryptCommand(root), new DownCommand(root), new UpCommand(root),
        new MakeMigrationCommand(root), new MigrateCommand(root), new MigrateStatusCommand(root),
        new MigrateRollbackCommand(root), new MigrateResetCommand(root), new MigrateRefreshCommand(root),
        new MigrateFreshCommand(root), new DbWipeCommand(root), new SeedCommand(root),
        new CacheClearCommand(root), new CachePruneCommand(root), new PailCommand(root), new EventListCommand(root),
        new QueueWorkCommand(root), new QueueRestartCommand(root), new QueueFailedCommand(root),
        new QueueRetryCommand(root), new QueueRetryBatchCommand(root), new QueueForgetCommand(root),
        new QueueFlushCommand(root), new QueuePruneFailedCommand(root), new QueueClearCommand(root),
        new QueuePruneBatchesCommand(root), new QueueMonitorCommand(root), new ScheduleListCommand(root),
        new ScheduleRunCommand(root), new ScheduleWorkCommand(root), new ScheduleClearCacheCommand(root),
        new ScheduleTestCommand(root), new ScheduleInterruptCommand(root),
    ];

    private static async Task<int> RunWithExitCodeAsync(Func<Task<int>> run)
    {
        try
        {
            return await run().ConfigureAwait(false);
        }
        catch (Exception error) when (IsRuntimeFailure(error))
        {
            Trace.TraceError("Console command failed: {0}", error);
            throw new InvalidDataException(Message("failed"), error);
        }
    }

    private static readonly Type[] RuntimeFailureTypes =
    [
        typeof(IOException), typeof(InvalidDataException), typeof(ArgumentException), typeof(InvalidOperationException),
        typeof(UnauthorizedAccessException), typeof(CryptographicException), typeof(NpgsqlException), typeof(RedisException),
        typeof(FormatException), typeof(TimeoutException), typeof(OverflowException),
    ];

    private static bool IsRuntimeFailure(Exception error) =>
        RuntimeFailureTypes.Any(type => type.IsInstanceOfType(error));
}
