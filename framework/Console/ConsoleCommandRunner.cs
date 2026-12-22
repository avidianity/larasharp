using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Console.Events;
using Larasharp.Framework.Console.IO;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Scheduling.Contracts;
using System.Globalization;
using System.Reflection;

namespace Larasharp.Framework.Console;

/// <summary>Executes discovered <see cref="ICommand"/> types for <see cref="Scheduling.Schedule.Command"/> and programmatic calls.</summary>
public sealed class ConsoleCommandRunner : IScheduledCommandRunner
{
    private readonly CommandIndex<(Command Definition, Type Type)> index = new();
    private readonly Dictionary<Type, Command> definitionsByType = [];
    private IApplicationExceptionHandler? exceptions;

    /// <summary>Initializes a new instance of the <see cref="ConsoleCommandRunner"/> class.</summary>
    /// <param name="commandTypes">The discovered command types annotated with <see cref="CommandSignatureAttribute"/>.</param>
    public ConsoleCommandRunner(IEnumerable<Type> commandTypes)
    {
        ArgumentNullException.ThrowIfNull(commandTypes);
        foreach (var type in commandTypes)
            RegisterType(type, nameof(commandTypes));
    }

    /// <summary>Attaches an <see cref="IApplicationExceptionHandler"/> to report command failures.</summary>
    public ConsoleCommandRunner UseExceptionHandler(IApplicationExceptionHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        exceptions = handler;
        return this;
    }

    /// <inheritdoc />
    public async Task RunAsync(string command, IReadOnlyList<string> arguments, IServiceProvider services, CancellationToken cancellationToken)
    {
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = await ExecuteAsync(command, arguments, services, TextWriter.Null, error, input: null, cancellationToken).ConfigureAwait(false);
        if (exitCode == CommandExitCodes.Success)
            return;
        var details = error.ToString().Trim();
        var message = details.Length > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Scheduled command '{command}' exited with code {exitCode}: {details}")
            : string.Create(CultureInfo.InvariantCulture, $"Scheduled command '{command}' exited with code {exitCode}.");
        throw new InvalidOperationException(message);
    }

    /// <summary>Executes a discovered command by name or alias and returns its exit code.</summary>
    public async Task<int> ExecuteAsync(
        string command,
        IReadOnlyList<string> arguments,
        IServiceProvider services,
        TextWriter output,
        TextWriter error,
        TextReader? input = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        var handler = ResolveExceptionHandler(services);
        (Command Definition, Type Type) entry;
        Arguments parsed;
        ICommand instance;
        try
        {
            entry = Resolve(command);
            parsed = entry.Definition.Parse(arguments);
            instance = (ICommand)services.GetRequiredService(entry.Type);
        }
        catch (Exception exception) when (handler is not null && (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
        {
            await handler.ReportAsync(exception, cancellationToken).ConfigureAwait(false);
            throw;
        }
        var context = new ConsoleContext(
            parsed,
            new ConsoleOutput(output, error),
            new ConsoleInput(input ?? TextReader.Null, output, interactive: input is not null),
            arguments,
            services,
            cancellationToken);
        return await ExecutePreparedAsync(instance, entry.Definition, arguments, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Executes a discovered command instance with already-parsed arguments and host services.</summary>
    public Task<int> ExecuteParsedAsync(ICommand instance, ConsoleContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(context);
        if (!definitionsByType.TryGetValue(instance.GetType(), out var definition))
            throw new InvalidOperationException($"Unknown command type '{instance.GetType().FullName}'.");
        return ExecutePreparedAsync(instance, definition, context.RawArguments, context, cancellationToken);
    }

    /// <summary>Invokes a discovered command and captures its exit code, stdout, and stderr.</summary>
    public async Task<CommandResult> CallAsync(
        string command,
        IReadOnlyList<string>? arguments,
        IServiceProvider services,
        TextReader? input = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(services);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            var exitCode = await ExecuteAsync(command, arguments ?? [], services, output, error, input, cancellationToken).ConfigureAwait(false);
            return new CommandResult(exitCode, output.ToString(), error.ToString());
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(exception.Message.AsMemory(), cancellationToken).ConfigureAwait(false);
            return new CommandResult(CommandExitCodes.Failure, output.ToString(), error.ToString());
        }
    }

    private Task<int> ExecutePreparedAsync(
        ICommand instance,
        Command definition,
        IReadOnlyList<string> rawArguments,
        ConsoleContext context,
        CancellationToken cancellationToken) =>
        ConsoleTelemetry.ExecuteAsync(definition.Name, async () =>
        {
            var events = context.Services?.GetService(typeof(IEventDispatcher)) as IEventDispatcher;
            var handler = ResolveExceptionHandler(context.Services);
            if (events is not null)
                await events.DispatchAsync(new CommandStarting(definition.Name, rawArguments), cancellationToken).ConfigureAwait(false);
            int exitCode;
            try
            {
                exitCode = await CommandIsolation.ExecuteAsync(instance, definition, context, fallbackAtomics: null, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (handler is not null && (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
            {
                await handler.ReportAsync(exception, cancellationToken).ConfigureAwait(false);
                throw;
            }
            if (events is not null)
                await events.DispatchAsync(new CommandFinished(definition.Name, rawArguments, exitCode), cancellationToken).ConfigureAwait(false);
            return exitCode;
        });

    private IApplicationExceptionHandler? ResolveExceptionHandler(IServiceProvider? services) =>
        exceptions ?? services?.GetService(typeof(IApplicationExceptionHandler)) as IApplicationExceptionHandler;

    private void RegisterType(Type type, string paramName)
    {
        var attribute = type.GetCustomAttribute<CommandSignatureAttribute>()
            ?? throw new ArgumentException($"Command type {type.FullName} is missing CommandSignatureAttribute.", paramName);
        var options = new CommandOptions(attribute.Aliases, attribute.Hidden, typeof(IIsolatableCommand).IsAssignableFrom(type));
        var definition = new Command(
            attribute.Signature,
            attribute.Description,
            static _ => Task.FromResult(CommandExitCodes.Success),
            options,
            isolatable: options.Isolatable);
        index.Add(definition, (definition, type), paramName);
        definitionsByType[type] = definition;
    }

    private (Command Definition, Type Type) Resolve(string command) =>
        index.TryGet(command, out var entry)
            ? entry
            : throw new InvalidOperationException($"Unknown scheduled command '{command}'.");
}
