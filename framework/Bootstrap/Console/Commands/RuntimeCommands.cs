using Larasharp.Framework.Bootstrap.Console.Commands.Cache;
using Larasharp.Framework.Bootstrap.Console.Commands.Configuration;
using Larasharp.Framework.Bootstrap.Console.Commands.Database;
using Larasharp.Framework.Bootstrap.Console.Commands.Logging;
using Larasharp.Framework.Bootstrap.Console.Commands.Queue;
using Larasharp.Framework.Bootstrap.Console.Commands.Scheduling;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation;
using Npgsql;
using StackExchange.Redis;
using System.Data.Common;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Bootstrap.Console.Commands;

/// <summary>Registers built-in runtime commands and discovered application console commands.</summary>
public static partial class RuntimeCommands
{
    /// <summary>The file in <c>lang/en</c> that lets an application replace these texts.</summary>
    internal const string TextsFile = "runtime.txt";

    private static readonly Lazy<Dictionary<string, string>> DefaultTexts = new(() =>
        new(Types.Select(Declaration).Select(static command => KeyValuePair.Create(RunningCommand.Of(command.Signature).Name, command.Description)), StringComparer.Ordinal)
        {
            ["failed"] = "Runtime command failed. Check configuration, permissions and service availability.",
        });

    internal static IEnumerable<Type> Types => BuiltIns("").Select(static command => command.GetType()).Concat(FrameworkProviders.Commands);

    /// <summary>The help text of every built-in command, and the message of a failure.</summary>
    internal static IReadOnlyDictionary<string, string> Texts => DefaultTexts.Value;

    public static string Message(string name) => CommandMessages.Get(name, AppContext.BaseDirectory, TextsFile, Texts);

    public static void Register(CommandRegistry line, ApplicationDefinition definition, string root, bool source = true)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(definition);
        foreach (var command in BuiltIns(root).Where(command => source || !command.Declaration.SourceOnly))
        {
            command.Definition = definition;
            line.Register(command.Declaration.Signature, Message(RunningCommand.Of(command.Declaration.Signature).Name), context => RunWithExitCodeAsync(() => WithStandardStreamsAsync(command.ReservesStandardOutput, async () =>
            {
                await command.HandleAsync(context.Arguments, context.Output, context.CancellationToken).ConfigureAwait(false);
                return CommandExitCodes.Success;
            })));
        }

        foreach (var type in FrameworkProviders.Commands)
            Add(type, Message(RunningCommand.Of(Declaration(type).Signature).Name), InvokeFrameworkAsync);
        foreach (var type in definition.CreateCommands().CommandTypes)
            Add(type, Declaration(type).Description, InvokeDiscoveredAsync);

        void Add(Type type, string description, Func<Type, ConsoleContext, Task<int>> invoke)
        {
            var attribute = Declaration(type);
            if (attribute.SourceOnly && !source)
                return;
            var options = new CommandOptions(attribute.Aliases, attribute.Hidden, typeof(IIsolatableCommand).IsAssignableFrom(type));
            line.Register(attribute.Signature, description, context => RunWithExitCodeAsync(() => WithStandardStreamsAsync(type.IsAssignableTo(typeof(IStandardStreamCommand)), () =>
                ConsoleHost.RunAsync(
                    definition, root, (services, token) => invoke(type, new ConsoleContext(context.Arguments, context.Output, context.Input, context.RawArguments, services, token)),
                    attribute, context.CancellationToken))),
                options);
        }
    }

    private static CommandSignatureAttribute Declaration(Type type) => type.GetCustomAttribute<CommandSignatureAttribute>()!;

    /// <summary>Sends everything that writes to the console to standard error while a command owns standard output.</summary>
    private static async Task<int> WithStandardStreamsAsync(bool reserved, Func<Task<int>> run)
    {
        if (!reserved)
            return await run().ConfigureAwait(false);
        var output = System.Console.Out;
        System.Console.SetOut(System.Console.Error);
        try
        {
            return await run().ConfigureAwait(false);
        }
        finally
        {
            System.Console.SetOut(output);
        }
    }

    /// <summary>A command of the framework tells no observer and no exception handler: those are for the commands of packages and of the application.</summary>
    private static Task<int> InvokeFrameworkAsync(Type type, ConsoleContext context) =>
        ConsoleCommand.RunAsync((ICommand)ActivatorUtilities.CreateInstance(context.Services!, type), context);

    private static Task<int> InvokeDiscoveredAsync(Type type, ConsoleContext context) =>
        context.Services!.GetRequiredService<ConsoleCommandRunner>()
            .ExecuteParsedAsync((ICommand)context.Services!.GetRequiredService(type), context, context.CancellationToken);

    private static RuntimeCommand[] BuiltIns(string root) =>
    [
        new AboutCommand(root), new ConfigShowCommand(root), new ConfigPublishCommand(root), new LangPublishCommand(root), new EnvInitCommand(root),
        new KeyGenerateCommand(root), new EnvEncryptCommand(root), new EnvDecryptCommand(root), new DownCommand(root), new UpCommand(root),
        new MakeMigrationCommand(root), new MigrateCommand(root), new MigrateStatusCommand(root),
        new MigrateRollbackCommand(root), new MigrateResetCommand(root), new MigrateRefreshCommand(root),
        new MigrateFreshCommand(root), new DbWipeCommand(root), new SeedCommand(root),
        new CacheClearCommand(root), new CachePruneCommand(root), new PailCommand(root),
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
            if (error is RuntimeCommandException || error.Data["larasharp.config.safe"] is true || NamesSetting(error))
                throw;
            throw new InvalidDataException(Message("failed"), error);
        }
    }

    /// <summary>The readers of settings use the bare name of a wrong setting as the message. A name is safe to show, a value is not.</summary>
    private static bool NamesSetting(Exception error) => error is InvalidDataException && SettingName().IsMatch(error.Message);

    [GeneratedRegex("^[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+\\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SettingName();

    private static readonly Type[] RuntimeFailureTypes =
    [
        typeof(IOException), typeof(InvalidDataException), typeof(ArgumentException), typeof(InvalidOperationException),
        typeof(UnauthorizedAccessException), typeof(CryptographicException), typeof(DbException), typeof(NpgsqlException), typeof(RedisException),
        typeof(FormatException), typeof(TimeoutException), typeof(OverflowException),
    ];

    private static bool IsRuntimeFailure(Exception error) =>
        RuntimeFailureTypes.Any(type => type.IsInstanceOfType(error));
}
