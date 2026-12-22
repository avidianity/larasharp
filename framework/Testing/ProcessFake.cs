using Larasharp.Framework.Process;
using Larasharp.Framework.Process.Contracts;
using Larasharp.Framework.Support;

namespace Larasharp.Framework.Testing;

/// <summary>In-memory process runner fake supporting wildcard stubbing, sequences, and execution assertions.</summary>
public sealed class ProcessFake : IProcessRunner
{
    private readonly Lock gate = new();
    private readonly List<RecordedProcess> recorded = [];
    private readonly List<(string Pattern, Func<PendingProcess, IProcessResult> Resolver)> rules = [];
    private bool preventStrayProcesses;
    private int nextProcessId = 1000;

    /// <summary>Gets all recorded process executions in invocation order.</summary>
    public IReadOnlyList<RecordedProcess> Recorded
    {
        get
        {
            lock (gate)
                return [.. recorded];
        }
    }

    /// <summary>Creates a <see cref="ProcessResult"/> stub with optional stdout, stderr, and exit code.</summary>
    public static ProcessResult Result(string output = "", string errorOutput = "", int exitCode = 0) =>
        new("", exitCode, output, errorOutput);

    /// <summary>Registers a new <see cref="ProcessFake"/> in dependency injection.</summary>
    public static ProcessFake Register(IServiceCollection services) =>
        new ProcessFake().Install(services);

    /// <summary>Installs this fake as the active <see cref="IProcessRunner"/> and <see cref="IProcessFactory"/> in DI.</summary>
    public ProcessFake Install(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        FakeRegistration.RegisterShared<IProcessRunner, ProcessFake>(services, this);
        FakeRegistration.RegisterShared<IProcessFactory, ProcessFactory>(services, CreateFactory());
        return this;
    }

    /// <summary>Creates a <see cref="ProcessFactory"/> backed by this fake.</summary>
    public ProcessFactory CreateFactory() => new(this);

    /// <summary>Stubs commands matching <paramref name="pattern"/> with a fixed <paramref name="result"/>.</summary>
    public ProcessFake Fake(string pattern, IProcessResult result)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(result);
        return Fake(pattern, _ => result);
    }

    /// <summary>Stubs commands matching <paramref name="pattern"/> using a dynamic <paramref name="handler"/>.</summary>
    public ProcessFake Fake(string pattern, Func<PendingProcess, IProcessResult> handler)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(handler);
        lock (gate)
            rules.Add((pattern, handler));
        return this;
    }

    /// <summary>Stubs commands matching <paramref name="pattern"/> with an ordered sequence of results.</summary>
    public ProcessFake FakeSequence(string pattern, params IProcessResult[] results)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(results);
        if (results.Length == 0 || results.Any(item => item is null))
            throw new ArgumentException("Fake process sequences must contain at least one non-null result.", nameof(results));

        var queue = new Queue<IProcessResult>(results);
        return Fake(pattern, _ =>
        {
            if (queue.Count == 0)
                throw new InvalidOperationException($"No more stubbed process responses in sequence for pattern '{pattern}'.");

            return queue.Dequeue();
        });
    }

    /// <summary>Throws an <see cref="InvalidOperationException"/> when an unstubbed command runs.</summary>
    public ProcessFake PreventStrayProcesses(bool prevent = true)
    {
        lock (gate)
            preventStrayProcesses = prevent;
        return this;
    }

    /// <inheritdoc />
    public Task<IProcessResult> RunAsync(
        PendingProcess process,
        Action<ProcessOutputType, string>? output = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(process);
        cancellationToken.ThrowIfCancellationRequested();
        var result = Execute(process, output);
        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public IInvokedProcess Start(
        PendingProcess process,
        Action<ProcessOutputType, string>? output = null)
    {
        ArgumentNullException.ThrowIfNull(process);
        var result = Execute(process, output);
        var pid = Interlocked.Increment(ref nextProcessId);
        return new FakeInvokedProcess(pid, result);
    }

    /// <summary>Throws unless at least one recorded command matches <paramref name="pattern"/>.</summary>
    public void AssertRan(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        FakeCheck.That(CountMatches(pattern) > 0, $"Expected process matching '{pattern}' to run.");
    }

    /// <summary>Throws unless at least one recorded execution satisfies <paramref name="predicate"/>.</summary>
    public void AssertRan(Func<PendingProcess, IProcessResult, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        var matched = Recorded.Any(entry => predicate(entry.Process, entry.Result));
        FakeCheck.That(matched, "Expected matching process execution was not recorded.");
    }

    /// <summary>Throws unless commands matching <paramref name="pattern"/> ran the exact number of times.</summary>
    public void AssertRanTimes(string pattern, int times)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var actual = CountMatches(pattern);
        FakeCheck.That(actual == times, $"Expected process matching '{pattern}' to run {times} time(s), found {actual}.");
    }

    /// <summary>Throws if any recorded command matches <paramref name="pattern"/>.</summary>
    public void AssertNotRan(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        var actual = CountMatches(pattern);
        FakeCheck.That(actual == 0, $"Unexpected process matching '{pattern}' ran {actual} time(s).");
    }

    /// <summary>Throws if any process execution was recorded.</summary>
    public void AssertNothingRan()
    {
        var actual = Recorded.Count;
        FakeCheck.That(actual == 0, $"Expected no processes to run, found {actual}.");
    }

    private IProcessResult Execute(PendingProcess process, Action<ProcessOutputType, string>? output)
    {
        var command = process.DisplayCommand;
        IProcessResult result;
        lock (gate)
        {
            result = ResolveLocked(process, command);
            recorded.Add(new RecordedProcess(process, result));
        }

        if (!process.IsQuiet && output is not null)
        {
            if (result.Output.Length > 0)
                output(ProcessOutputType.Out, result.Output);
            if (result.ErrorOutput.Length > 0)
                output(ProcessOutputType.Err, result.ErrorOutput);
        }

        return result;
    }

    private IProcessResult ResolveLocked(PendingProcess process, string command)
    {
        foreach (var (pattern, resolver) in rules)
        {
            if (!Str.Is(pattern, command))
                continue;

            return NormalizeCommand(resolver(process), command);
        }

        if (preventStrayProcesses)
            throw new InvalidOperationException($"Attempted to run unexpected process '{command}'.");

        return new ProcessResult(command, 0, "", "");
    }

    private static IProcessResult NormalizeCommand(IProcessResult result, string command) =>
        string.IsNullOrEmpty(result.Command)
            ? new ProcessResult(command, result.ExitCode, result.Output, result.ErrorOutput)
            : result;

    private int CountMatches(string pattern) =>
        Recorded.Count(entry => Str.Is(pattern, entry.Process.DisplayCommand));
}
