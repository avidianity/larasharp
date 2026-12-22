using Larasharp.Framework.Console.IO;

namespace Larasharp.Framework.Console;

/// <summary>Execution context supplied to <see cref="ConsoleCommand"/> and delegate command handlers.</summary>
public sealed class ConsoleContext
{
    /// <summary>Initializes a new instance of the <see cref="ConsoleContext"/> class.</summary>
    public ConsoleContext(
        Arguments arguments,
        ConsoleOutput output,
        ConsoleInput input,
        IServiceProvider? services = null,
        CancellationToken cancellationToken = default)
        : this(arguments, output, input, [], services, cancellationToken)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="ConsoleContext"/> class with raw argument tokens.</summary>
    public ConsoleContext(
        Arguments arguments,
        ConsoleOutput output,
        ConsoleInput input,
        IReadOnlyList<string> rawArguments,
        IServiceProvider? services = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(rawArguments);
        Arguments = arguments;
        Output = output;
        Input = input;
        RawArguments = rawArguments;
        Services = services;
        CancellationToken = cancellationToken;
    }

    /// <summary>Gets the parsed arguments and options.</summary>
    public Arguments Arguments { get; }

    /// <summary>Gets the raw argument tokens supplied when the command was invoked.</summary>
    public IReadOnlyList<string> RawArguments { get; }

    /// <summary>Gets the formatted console output helper.</summary>
    public ConsoleOutput Output { get; }

    /// <summary>Gets the interactive prompt helper.</summary>
    public ConsoleInput Input { get; }

    /// <summary>Gets the scoped service provider when executed through a host or dispatcher.</summary>
    public IServiceProvider? Services { get; }

    /// <summary>Gets the cancellation token for the current execution.</summary>
    public CancellationToken CancellationToken { get; }

    /// <summary>Reads a scalar argument by name.</summary>
    public string? Argument(string name) => Arguments.Get(name);

    /// <summary>Reads all values of an array argument by name.</summary>
    public IReadOnlyList<string> ArgumentsOf(string name) => Arguments.All(name);

    /// <summary>Reads a scalar option by name.</summary>
    public string? Option(string name) => Arguments.Get(name);

    /// <summary>Reads all values of an array option by name.</summary>
    public IReadOnlyList<string> OptionsOf(string name) => Arguments.All(name);

    /// <summary>Checks whether a flag or option was provided or has a default.</summary>
    public bool HasOption(string name) => Arguments.Has(name);
}
