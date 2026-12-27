using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Foundation;
using StackExchange.Redis;
using System.Data.Common;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Bootstrap.Console.Commands;

/// <summary>Registers built-in runtime commands and discovered application console commands.</summary>
public static partial class RuntimeCommands
{
    /// <summary>The file in <c>lang/en</c> that lets an application replace these texts.</summary>
    internal const string TextsFile = "runtime.txt";

    private static readonly Lazy<Dictionary<string, string>> DefaultTexts = new(() =>
        new(Types.Select(CommandSignatureAttribute.Of).Select(static command => KeyValuePair.Create(command.Name, command.Description)), StringComparer.Ordinal)
        {
            ["failed"] = "Runtime command failed. Check configuration, permissions and service availability.",
        });

    internal static IEnumerable<Type> Types => FrameworkProviders.Commands;

    /// <summary>The help text of every built-in command, and the message of a failure.</summary>
    internal static IReadOnlyDictionary<string, string> Texts => DefaultTexts.Value;

    public static string Message(string name) => CommandMessages.Get(name, AppContext.BaseDirectory, TextsFile, Texts);

    public static void Register(CommandRegistry line, ApplicationDefinition definition, string root, bool source = true)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(definition);
        foreach (var type in FrameworkProviders.Commands)
        {
            var description = Message(CommandSignatureAttribute.Of(type).Name);
            if (type.IsAssignableTo(typeof(RuntimeCommand)))
                AddWithoutContainer(type, description);
            else
                Add(type, description, InvokeFrameworkAsync);
        }
        foreach (var type in definition.CreateCommands().CommandTypes)
            Add(type, CommandSignatureAttribute.Of(type).Description, InvokeDiscoveredAsync);

        void AddWithoutContainer(Type type, string description)
        {
            var attribute = CommandSignatureAttribute.Of(type);
            if (attribute.SourceOnly && !source)
                return;
            var command = (RuntimeCommand)Activator.CreateInstance(type, root)!;
            command.Definition = definition;
            line.Register(attribute.Signature, description, context => RunWithExitCodeAsync(() => WithStandardStreamsAsync(command.ReservesStandardOutput, async () =>
            {
                await command.HandleAsync(context.Arguments, context.Output, context.CancellationToken).ConfigureAwait(false);
                return CommandExitCodes.Success;
            })));
        }

        void Add(Type type, string description, Func<Type, ConsoleContext, Task<int>> invoke)
        {
            var attribute = CommandSignatureAttribute.Of(type);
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

    private static async Task<int> RunWithExitCodeAsync(Func<Task<int>> run)
    {
        try
        {
            return await run().ConfigureAwait(false);
        }
        catch (Exception error) when (IsRuntimeFailure(error) || ProviderRegistry.FindFailedProvider(error) is not null)
        {
            Trace.TraceError("Console command failed: {0}", error);
            if (error is CommandFailedException || error.Data["larasharp.config.safe"] is true || NamesSetting(error))
                throw;
            if (ProviderRegistry.FindFailedProvider(error) is { } provider)
                throw new CommandFailedException($"The provider {provider} failed in Register with {error.GetType().FullName}.", error);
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
        typeof(UnauthorizedAccessException), typeof(CryptographicException), typeof(DbException), typeof(RedisException),
        typeof(FormatException), typeof(TimeoutException), typeof(OverflowException),
    ];

    private static bool IsRuntimeFailure(Exception error) =>
        RuntimeFailureTypes.Any(type => type.IsInstanceOfType(error));
}
