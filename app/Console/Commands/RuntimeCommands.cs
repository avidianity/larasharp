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
            line.Register(command.Signature, command.Description,
                (args, output) => RunAsync(() => command.HandleAsync(args, output, CancellationToken.None)));

        foreach (var type in new ConsoleServiceProvider(typeof(RuntimeCommands).Assembly).CommandTypes)
        {
            var command = type.GetCustomAttribute<CommandSignatureAttribute>()!;
            line.Register(command.Signature, command.Description,
                (args, output) => RunAsync(() => ConsoleHost.RunAsync(root,
                    (services, token) => ((ICommand)services.GetRequiredService(type)).HandleAsync(args, output, token))));
        }
    }

    private static RuntimeCommand[] BuiltIns(string root) =>
    [
        new AboutCommand(root), new ConfigShowCommand(root), new EnvInitCommand(root),
        new EnvEncryptCommand(root), new EnvDecryptCommand(root), new DownCommand(root), new UpCommand(root),
        new MakeMigrationCommand(root), new MigrateCommand(root), new MigrateStatusCommand(root),
        new MigrateRollbackCommand(root), new MigrateResetCommand(root), new MigrateRefreshCommand(root),
        new MigrateFreshCommand(root), new DbWipeCommand(root), new SeedCommand(root),
        new CacheClearCommand(root), new PailCommand(root), new EventListCommand(root),
        new QueueWorkCommand(root), new QueueRestartCommand(root), new QueueFailedCommand(root),
        new QueueRetryCommand(root), new QueueRetryBatchCommand(root), new QueueForgetCommand(root),
        new QueueFlushCommand(root), new QueuePruneFailedCommand(root), new QueueClearCommand(root),
        new QueuePruneBatchesCommand(root), new QueueMonitorCommand(root), new ScheduleListCommand(root),
        new ScheduleRunCommand(root), new ScheduleWorkCommand(root), new ScheduleClearCacheCommand(root),
        new ScheduleTestCommand(root), new ScheduleInterruptCommand(root),
    ];

    private static async Task RunAsync(Func<Task> run)
    {
        try
        {
            await run().ConfigureAwait(false);
        }
        catch (Exception error) when (IsRuntimeFailure(error))
        {
            throw new InvalidDataException(Message("failed"));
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
