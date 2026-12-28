using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Database.Commands;
using System.Diagnostics;

namespace Larasharp.Framework.Bootstrap.Console.Commands;

/// <summary>Registers built-in runtime commands and discovered application console commands.</summary>
public static class RuntimeCommands
{
    /// <summary>The file in <c>lang/en</c> that lets an application replace these texts.</summary>
    internal const string TextsFile = "runtime.txt";

    private static readonly Lazy<Dictionary<string, string>> DefaultTexts = new(() =>
        new(FrameworkProviders.Commands.Select(static command => KeyValuePair.Create(command.Signature.Name, command.Signature.Description)), StringComparer.Ordinal)
        {
            ["failed"] = "Runtime command failed. Check configuration, permissions and service availability. Check the application log if available.",
        });

    /// <summary>The help text of every built-in command, and the message of a failure.</summary>
    internal static IReadOnlyDictionary<string, string> Texts => DefaultTexts.Value;

    public static string Message(string name) => CommandMessages.Get(name, AppContext.BaseDirectory, TextsFile, Texts);

    public static void Register(CommandRegistry line, ApplicationDefinition definition, string root, bool source = true)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(definition);
        foreach (var command in FrameworkProviders.Commands)
        {
            var description = Message(command.Signature.Name);
            if (command.Type.IsAssignableTo(typeof(RuntimeCommand)))
                AddWithoutContainer(command, description);
            else
                RegisterFramework(line, definition, root, command, description, source);
        }
        foreach (var command in definition.CreateCommands().CommandEntries)
            Add(line, definition, root, command, command.Signature.Description, source, InvokeDiscoveredAsync);

        void AddWithoutContainer(CommandEntry entry, string description)
        {
            var attribute = entry.Signature;
            if (attribute.SourceOnly && !source)
                return;
            var command = (RuntimeCommand)Activator.CreateInstance(entry.Type, root)!;
            command.Definition = definition;
            line.Register(attribute.Signature, description, context => RunWithExitCodeAsync(() => WithStandardStreamsAsync(command.ReservesStandardOutput, async () =>
            {
                await command.HandleAsync(context.Arguments, context.Output, context.CancellationToken).ConfigureAwait(false);
                return CommandExitCodes.Success;
            }), context.CancellationToken));
        }
    }

    internal static void RegisterFramework(CommandRegistry line, ApplicationDefinition definition, string root,
        CommandEntry command, string description, bool source = true) =>
        Add(line, definition, root, command, description, source, InvokeFrameworkAsync);

    private static void Add(CommandRegistry line, ApplicationDefinition definition, string root, CommandEntry command,
        string description, bool source, Func<CommandEntry, ConsoleContext, Task<int>> invoke)
    {
        var attribute = command.Signature;
        if (attribute.SourceOnly && !source)
            return;
        if (command.Type == typeof(MigrationsPublishCommand))
        {
            line.Register(attribute.Signature, description, context =>
                RunWithExitCodeAsync(() => InstalledDatabaseDrivers.PublishAsync(definition, root, context), context.CancellationToken));
            return;
        }
        var options = new CommandOptions(attribute.Aliases, attribute.Hidden, command.Type.IsAssignableTo(typeof(IIsolatableCommand)))
        {
            RecordsOwnTelemetry = true,
        };
        var reserved = command.Type.IsAssignableTo(typeof(IStandardStreamCommand));
        line.Register(attribute.Signature, description, context => RunWithExitCodeAsync(() => WithStandardStreamsAsync(reserved, () =>
            ConsoleHost.RunAsync(
                definition, root, (services, token) => invoke(command, new ConsoleContext(context.Arguments, context.Output, context.Input, context.RawArguments, services, token)),
                attribute, context.CancellationToken, reserved)), context.CancellationToken),
            options);
    }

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
    private static Task<int> InvokeFrameworkAsync(CommandEntry command, ConsoleContext context) =>
        ConsoleTelemetry.ExecuteAsync(
            command.Signature.Name,
            () => CommandIsolation.ExecuteAsync((ICommand)ActivatorUtilities.CreateInstance(context.Services!, command.Type),
                command.Signature.Name, context, fallbackAtomics: null, context.CancellationToken));

    private static Task<int> InvokeDiscoveredAsync(CommandEntry command, ConsoleContext context) =>
        context.Services!.GetRequiredService<ConsoleCommandRunner>()
            .ExecuteParsedAsync((ICommand)context.Services!.GetRequiredService(command.Type), context, context.CancellationToken);

    internal static InvalidDataException StartupFailure(Exception error) =>
        error.Data["larasharp.config.safe"] is true
            ? Framework.Configuration.SettingsError.From(error)
            : new InvalidDataException(Message("failed"), error);

    private static async Task<int> RunWithExitCodeAsync(Func<Task<int>> run, CancellationToken cancellationToken)
    {
        try
        {
            return await run().ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException
            && (error is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
        {
            Trace.TraceError("Console command failed: {0}", error);
            if (error is CommandFailedException || (error is InvalidDataException && error.Data["larasharp.config.safe"] is true))
                throw;
            if (ProviderRegistry.FindFailedProvider(error) is { } provider)
                throw new CommandFailedException($"The provider {provider} failed in Register with {error.GetType().FullName}.", error);
            throw StartupFailure(error);
        }
    }
}
