using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Console.Events;
using Larasharp.Framework.Console.Generators;
using Larasharp.Framework.Console.IO;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;
using System.Globalization;
using System.Reflection;

namespace Larasharp.Framework.Console;

/// <summary>Registers, parses, dispatches, and inspects console commands.</summary>
public sealed class CommandRegistry
{
    private readonly CommandIndex<Command> index = new();
    private IEventDispatcher? events;
    private IAtomicStore? atomics;
    private IApplicationExceptionHandler? exceptions;

    /// <summary>Creates a command registry preloaded with built-in <c>list</c>, <c>help</c>, and optional code generators.</summary>
    public static CommandRegistry Create(string root, bool source = true)
    {
        var line = new CommandRegistry();
        line.Register("list {namespace?} {--json}", Message("list"), line.List);
        line.Register("help {command?}", Message("help"), line.Help);
        if (source)
            CodeGenerators.Register(line, root);
        return line;
    }

    /// <summary>Attaches an <see cref="IEventDispatcher"/> to emit <see cref="CommandStarting"/> and <see cref="CommandFinished"/>.</summary>
    public CommandRegistry UseEvents(IEventDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        events = dispatcher;
        return this;
    }

    /// <summary>Attaches an <see cref="IAtomicStore"/> for <see cref="IIsolatableCommand"/> locks.</summary>
    public CommandRegistry UseAtomics(IAtomicStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        atomics = store;
        return this;
    }

    /// <summary>Attaches an <see cref="IApplicationExceptionHandler"/> to report command failures.</summary>
    public CommandRegistry UseExceptionHandler(IApplicationExceptionHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        exceptions = handler;
        return this;
    }

    /// <summary>Registers a command handler returning <see cref="Task"/> (exit code 0 on success).</summary>
    public void Register(string signature, string description, Func<Arguments, TextWriter, Task> handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        Register(signature, description, async context =>
        {
            await handle(context.Arguments, context.Output.Writer).ConfigureAwait(false);
            return CommandExitCodes.Success;
        });
    }

    /// <summary>Registers a command handler with metadata options.</summary>
    public void Register(string signature, string description, Func<Arguments, TextWriter, Task> handle, CommandOptions options)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(options);
        Register(signature, description, async context =>
        {
            await handle(context.Arguments, context.Output.Writer).ConfigureAwait(false);
            return CommandExitCodes.Success;
        }, options);
    }

    /// <summary>Registers a command handler receiving <see cref="ConsoleContext"/> and returning an explicit exit code.</summary>
    public void Register(string signature, string description, Func<ConsoleContext, Task<int>> handle, CommandOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(signature);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(handle);
        var command = new Command(signature, description, handle, options, isolatable: options?.Isolatable ?? false);
        index.Add(command, command, nameof(signature));
    }

    /// <summary>Registers an <see cref="ICommand"/> instance annotated with <see cref="CommandSignatureAttribute"/>.</summary>
    public void Register(ICommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var attribute = command.GetType().GetCustomAttribute<CommandSignatureAttribute>()
            ?? throw new ArgumentException($"Command type {command.GetType().FullName} is missing CommandSignatureAttribute.", nameof(command));
        var options = new CommandOptions(attribute.Aliases, attribute.Hidden, command is IIsolatableCommand);
        Command? definition = null;
        definition = new Command(
            attribute.Signature,
            attribute.Description,
            context => CommandIsolation.ExecuteAsync(command, definition!, context, atomics, context.CancellationToken),
            options,
            isolatable: options.Isolatable);
        index.Add(definition, definition, nameof(command));
    }

    /// <summary>Executes CLI arguments and writes to <paramref name="output"/> and <paramref name="error"/>.</summary>
    public Task<int> RunAsync(string[] args, TextWriter output, TextWriter error) =>
        RunAsync(args, output, error, input: null, CancellationToken.None);

    /// <summary>Executes CLI arguments with optional input stream and cancellation token.</summary>
    public async Task<int> RunAsync(
        string[] args,
        TextWriter output,
        TextWriter error,
        TextReader? input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        try
        {
            return await DispatchAsync(args, output, error, input, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            if (exceptions is not null)
                await exceptions.ReportAsync(exception, cancellationToken).ConfigureAwait(false);
            await error.WriteLineAsync(exception.Message.AsMemory(), cancellationToken).ConfigureAwait(false);
            return CommandExitCodes.Failure;
        }
        catch (Exception exception) when (exceptions is not null && (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
        {
            await exceptions.ReportAsync(exception, cancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Invokes a registered command programmatically and captures its exit code, stdout, and stderr.</summary>
    public async Task<CommandResult> CallAsync(
        string command,
        IReadOnlyList<string>? arguments = null,
        TextReader? input = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var args = BuildInvocationArgs(command, arguments ?? []);
        var exitCode = await RunAsync(args, output, error, input, cancellationToken).ConfigureAwait(false);
        return new CommandResult(exitCode, output.ToString(), error.ToString());
    }

    /// <summary>Looks up a localized CLI message by key.</summary>
    public static string Message(string key) => CommandMessages.Get(key, AppContext.BaseDirectory);

    internal static string Message(string key, string baseDirectory) => CommandMessages.Get(key, baseDirectory);

    private static string[] BuildInvocationArgs(string command, IReadOnlyList<string> arguments)
    {
        if (arguments.Count == 0)
            return [command];
        var args = new string[arguments.Count + 1];
        args[0] = command;
        for (var i = 0; i < arguments.Count; i++)
            args[i + 1] = arguments[i];
        return args;
    }

    private async Task<int> DispatchAsync(
        string[] args, TextWriter output, TextWriter error, TextReader? input, CancellationToken cancellationToken)
    {
        if (args.Length == 0)
        {
            await List(new Arguments(), output).ConfigureAwait(false);
            return CommandExitCodes.Success;
        }
        if (IsHelp(args[0]))
            return await DispatchHelpAsync(args, output).ConfigureAwait(false);
        var command = Find(args[0]);
        var tokens = args.Skip(1).ToArray();
        if (HasHelp(command, tokens))
        {
            await ShowAsync(command.Name, output).ConfigureAwait(false);
            return CommandExitCodes.Success;
        }
        return await ExecuteCommandAsync(command, tokens, output, error, input, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> DispatchHelpAsync(string[] args, TextWriter output)
    {
        var rest = args.Skip(1).ToArray();
        if (rest.TakeWhile(token => token != "--").Any(IsHelp))
            await ShowAsync("help", output).ConfigureAwait(false);
        else
            await Help(Find("help").Parse(rest), output).ConfigureAwait(false);
        return CommandExitCodes.Success;
    }

    private Task<int> ExecuteCommandAsync(
        Command command, string[] tokens, TextWriter output, TextWriter error, TextReader? input, CancellationToken cancellationToken)
    {
        var parsed = command.Parse(tokens);
        var consoleOutput = new ConsoleOutput(output, error);
        var consoleInput = new ConsoleInput(input ?? TextReader.Null, output, interactive: input is not null);
        var context = new ConsoleContext(parsed, consoleOutput, consoleInput, tokens, services: null, cancellationToken);
        return ConsoleTelemetry.ExecuteAsync(command.Name, async () =>
        {
            if (events is not null)
                await events.DispatchAsync(new CommandStarting(command.Name, tokens), cancellationToken).ConfigureAwait(false);
            var exitCode = await command.Handle(context).ConfigureAwait(false);
            if (events is not null)
                await events.DispatchAsync(new CommandFinished(command.Name, tokens, exitCode), cancellationToken).ConfigureAwait(false);
            return exitCode;
        });
    }

    private static bool HasHelp(Command command, IEnumerable<string> tokens)
    {
        var expectValue = false;
        foreach (var token in tokens)
        {
            if (expectValue)
            {
                expectValue = false;
                continue;
            }
            if (token == "--")
                return false;
            if (IsHelp(token))
                return true;
            expectValue = command.TakesValue(token);
        }
        return false;
    }

    private static bool IsHelp(string token) => token is "-h" or "--help";

    private Command Find(string name) =>
        index.TryGet(name, out var command) ? command : throw new InvalidDataException(Message("unknown"));

    private Task Help(Arguments args, TextWriter output) => ShowAsync(args.Get("command"), output);

    private Task ShowAsync(string? name, TextWriter output) =>
        name is null ? List(new Arguments(), output) : CommandHelpFormatter.WriteHelpAsync(Find(name), output);

    private Task List(Arguments args, TextWriter output) =>
        CommandHelpFormatter.WriteListAsync(index.PrimaryValues, args.Get("namespace"), args.Has("json"), output);
}
