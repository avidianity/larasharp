using Larasharp.App.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Npgsql;
using StackExchange.Redis;

namespace Larasharp.App.Console.Commands;

internal static class RuntimeCommands
{
    private static readonly Dictionary<string, string> Messages =
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "lang", "en", "runtime.txt"))
            .Select(row => row.Split(' ', 2)).ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);

    internal static string Message(string name) => Messages[name];

    internal static void Register(CommandRegistry line, string root)
    {
        foreach (var command in BuiltIns(root))
            line.Register(command.Signature, command.Description,
                (args, output) => RunAsync(() => command.HandleAsync(args, output, CancellationToken.None)));

        foreach (var type in typeof(RuntimeCommands).Assembly.GetTypes().Where(IsApplicationCommand))
        {
            var command = (ICommand)Activator.CreateInstance(type)!;
            line.Register(command.Signature, command.Description,
                (args, output) => RunAsync(() => ConsoleHost.RunAsync(root,
                    (_, token) => command.HandleAsync(args, output, token))));
        }
    }

    private static bool IsApplicationCommand(Type type) =>
        type is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false }
        && type.IsAssignableTo(typeof(ICommand)) && !type.IsAssignableTo(typeof(RuntimeCommand))
        && type.GetConstructor(Type.EmptyTypes) is not null;

    private static RuntimeCommand[] BuiltIns(string root) =>
    [
        new AboutCommand(root), new ConfigShowCommand(root), new EnvInitCommand(root),
        new MakeMigrationCommand(root), new MigrateCommand(root), new MigrateStatusCommand(root),
        new MigrateFreshCommand(root), new SeedCommand(root),
        new CacheClearCommand(root), new PailCommand(root), new EventListCommand(root),
        new QueueWorkCommand(root), new QueueRestartCommand(root), new QueueFailedCommand(root),
        new QueueRetryCommand(root), new QueueForgetCommand(root), new QueueFlushCommand(root),
        new QueuePruneFailedCommand(root), new ScheduleListCommand(root), new ScheduleRunCommand(root),
        new ScheduleWorkCommand(root),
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

    private static bool IsRuntimeFailure(Exception error) =>
        error is IOException or InvalidDataException or ArgumentException or InvalidOperationException
            or UnauthorizedAccessException or NpgsqlException or RedisException
            or FormatException or TimeoutException or OverflowException;
}
