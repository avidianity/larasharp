using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Scheduling.Contracts;
using System.Reflection;

namespace Larasharp.Framework.Console;

/// <summary>Executes discovered <see cref="ICommand"/> types for <see cref="Scheduling.Schedule.Command"/>.</summary>
public sealed class ConsoleCommandRunner : IScheduledCommandRunner
{
    private readonly Dictionary<string, (Command Definition, Type Type)> commands = new(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="ConsoleCommandRunner"/> class.</summary>
    /// <param name="commandTypes">The discovered command types annotated with <see cref="CommandSignatureAttribute"/>.</param>
    public ConsoleCommandRunner(IEnumerable<Type> commandTypes)
    {
        ArgumentNullException.ThrowIfNull(commandTypes);
        foreach (var type in commandTypes)
        {
            var attribute = type.GetCustomAttribute<CommandSignatureAttribute>()
                ?? throw new ArgumentException($"Command type {type.FullName} is missing CommandSignatureAttribute.", nameof(commandTypes));
            var definition = new Command(attribute.Signature, attribute.Description, static (_, _) => Task.CompletedTask);
            if (!commands.TryAdd(definition.Name, (definition, type)))
                throw new ArgumentException($"Duplicate command: {definition.Name}", nameof(commandTypes));
        }
    }

    /// <inheritdoc />
    public Task RunAsync(string command, IReadOnlyList<string> arguments, IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(services);
        if (!commands.TryGetValue(command, out var entry))
            throw new InvalidOperationException($"Unknown scheduled command '{command}'.");
        var parsed = entry.Definition.Parse(arguments);
        var instance = (ICommand)services.GetRequiredService(entry.Type);
        return instance.HandleAsync(parsed, TextWriter.Null, cancellationToken);
    }
}
