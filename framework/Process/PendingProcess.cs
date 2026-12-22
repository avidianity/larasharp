using System.Collections.ObjectModel;
using Larasharp.Framework.Process.Contracts;

namespace Larasharp.Framework.Process;

/// <summary>Immutable fluent configuration builder for an external process execution.</summary>
public sealed class PendingProcess
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    private readonly IProcessRunner runner;
    private readonly ProcessOptions options;

    public PendingProcess(IProcessRunner runner)
        : this(runner, ProcessOptions.Default)
    {
    }

    private PendingProcess(IProcessRunner runner, ProcessOptions options)
    {
        ArgumentNullException.ThrowIfNull(runner);
        this.runner = runner;
        this.options = options;
    }

    public string? CommandLine => options.CommandLine;
    public string? FileName => options.FileName;
    public IReadOnlyList<string> Arguments => options.Arguments;
    public string? WorkingDirectory => options.WorkingDirectory;
    public IReadOnlyDictionary<string, string?> Environment => options.Environment;
    public TimeSpan? TimeoutDuration => options.TimeoutDuration;
    public TimeSpan? IdleTimeoutDuration => options.IdleTimeoutDuration;
    public bool IsQuiet => options.IsQuiet;
    public string? StandardInput => options.StandardInput;

    public string DisplayCommand =>
        FileName is not null
            ? ProcessStartInfoBuilder.FormatDisplayCommand(FileName, Arguments)
            : CommandLine ?? "";

    public PendingProcess Path(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new(runner, options with { WorkingDirectory = path });
    }

    public PendingProcess Env(IReadOnlyDictionary<string, string?> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var merged = new Dictionary<string, string?>(Environment, StringComparer.Ordinal);
        foreach (var (key, value) in variables)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            merged[key] = value;
        }

        return new(runner, options with { Environment = new ReadOnlyDictionary<string, string?>(merged) });
    }

    public PendingProcess Timeout(TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        return new(runner, options with { TimeoutDuration = timeout });
    }

    public PendingProcess IdleTimeout(TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        return new(runner, options with { IdleTimeoutDuration = timeout });
    }

    public PendingProcess Forever() =>
        new(runner, options with { TimeoutDuration = null, IdleTimeoutDuration = null });

    public PendingProcess Quietly() =>
        new(runner, options with { IsQuiet = true });

    public PendingProcess Input(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new(runner, options with { StandardInput = input });
    }

    public PendingProcess Command(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        return new(runner, options with { CommandLine = command, FileName = null, Arguments = [] });
    }

    public PendingProcess WithArguments(string fileName, params string[] arguments) =>
        WithArguments(fileName, (IReadOnlyList<string>)arguments);

    public PendingProcess WithArguments(string fileName, IReadOnlyList<string> arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(arguments);
        var copy = new string[arguments.Count];
        for (var i = 0; i < arguments.Count; i++)
        {
            copy[i] = arguments[i]
                ?? throw new ArgumentException("Process arguments must not contain null entries.", nameof(arguments));
        }

        return new(runner, options with { CommandLine = null, FileName = fileName, Arguments = copy });
    }

    public Task<IProcessResult> RunAsync(
        Action<ProcessOutputType, string>? output = null,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        return runner.RunAsync(this, output, cancellationToken);
    }

    public Task<IProcessResult> RunAsync(
        string command,
        Action<ProcessOutputType, string>? output = null,
        CancellationToken cancellationToken = default) =>
        Command(command).RunAsync(output, cancellationToken);

    public Task<IProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<ProcessOutputType, string>? output = null,
        CancellationToken cancellationToken = default) =>
        WithArguments(fileName, arguments).RunAsync(output, cancellationToken);

    public IInvokedProcess Start(Action<ProcessOutputType, string>? output = null)
    {
        EnsureConfigured();
        return runner.Start(this, output);
    }

    public IInvokedProcess Start(string command, Action<ProcessOutputType, string>? output = null) =>
        Command(command).Start(output);

    public IInvokedProcess Start(
        string fileName,
        IReadOnlyList<string> arguments,
        Action<ProcessOutputType, string>? output = null) =>
        WithArguments(fileName, arguments).Start(output);

    private void EnsureConfigured()
    {
        if (CommandLine is null && FileName is null)
            throw new InvalidOperationException("No command or executable has been specified.");
    }
}
