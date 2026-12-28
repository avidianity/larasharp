using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Scheduling.Contracts;

namespace Larasharp.Framework.Scheduling;

/// <summary>The one list of timed jobs, callbacks, and commands, like Laravel's schedule.</summary>
public sealed class Schedule
{
    private readonly List<ScheduledJob> jobs = [];

    /// <summary>Gets the scheduled entries in registration order.</summary>
    public IReadOnlyList<ScheduledJob> Jobs => jobs;

    /// <summary>Schedules a job instance, pushed onto the queue whenever due.</summary>
    /// <param name="job">The job.</param>
    /// <param name="options">Where to dispatch it.</param>
    /// <returns>The entry, for frequency and constraints.</returns>
    public ScheduledJob Job(Job job, DispatchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Add(new ScheduledJob(JobRegistry.NameOf(job.GetType()), () => job, options ?? new DispatchOptions()));
    }

    /// <summary>Schedules a job created fresh on each due tick by <paramref name="factory"/>.</summary>
    /// <typeparam name="T">The job type.</typeparam>
    /// <param name="factory">Creates the job instance for each scheduled run.</param>
    /// <param name="options">Where to dispatch it.</param>
    /// <returns>The entry, for frequency and constraints.</returns>
    public ScheduledJob Job<T>(Func<T> factory, DispatchOptions? options = null)
        where T : Job
    {
        ArgumentNullException.ThrowIfNull(factory);
        return Add(new ScheduledJob(JobRegistry.NameOf(typeof(T)), () => factory() ?? throw new InvalidOperationException($"Job factory for {typeof(T).Name} returned null."), options ?? new DispatchOptions()));
    }

    /// <summary>Schedules a job created fresh on each due tick with its parameterless constructor.</summary>
    /// <typeparam name="T">The job type.</typeparam>
    /// <returns>The entry, for frequency and constraints.</returns>
    public ScheduledJob Job<T>()
        where T : Job, new() => Job(() => new T());

    /// <summary>Schedules a job created fresh on each due tick with custom dispatch options.</summary>
    /// <typeparam name="T">The job type.</typeparam>
    /// <param name="options">Where to dispatch it.</param>
    /// <returns>The entry, for frequency and constraints.</returns>
    public ScheduledJob Job<T>(DispatchOptions options)
        where T : Job, new()
    {
        ArgumentNullException.ThrowIfNull(options);
        return Job(() => new T(), options);
    }

    /// <summary>Schedules a job onto a specific queue and optional connection.</summary>
    /// <typeparam name="T">The job type.</typeparam>
    /// <param name="queue">The target queue name.</param>
    /// <param name="connection">The optional connection name.</param>
    /// <returns>The entry, for frequency and constraints.</returns>
    public ScheduledJob Job<T>(string queue, string? connection = null)
        where T : Job, new()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queue);
        return Job(() => new T(), new DispatchOptions { Queue = queue.Trim(), Connection = connection });
    }

    /// <summary>Schedules an inline async callback that runs in a fresh DI scope whenever due.</summary>
    /// <param name="name">The entry name used for locks and listings.</param>
    /// <param name="callback">The callback to invoke.</param>
    /// <returns>The entry, for frequency and constraints.</returns>
    public ScheduledJob Call(string name, Func<CancellationToken, Task> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return Call(name, (_, token) => callback(token));
    }

    /// <summary>Schedules an inline async callback receiving the scoped <see cref="IServiceProvider"/>.</summary>
    /// <param name="name">The entry name used for locks and listings.</param>
    /// <param name="callback">The callback to invoke.</param>
    /// <returns>The entry, for frequency and constraints.</returns>
    public ScheduledJob Call(string name, Func<IServiceProvider?, CancellationToken, Task> callback)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(callback);
        return Add(new ScheduledJob(name.Trim(), callback));
    }

    /// <summary>Schedules a registered console command by name, executed via <see cref="IScheduledCommandRunner"/>.</summary>
    /// <param name="command">The command name.</param>
    /// <param name="arguments">Optional raw CLI arguments.</param>
    /// <returns>The entry, for frequency and constraints.</returns>
    public ScheduledJob Command(string command, params string[] arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(arguments);
        var trimmed = command.Trim();
        var args = arguments.ToArray();
        var displayName = args.Length == 0 ? trimmed : $"{trimmed} {string.Join(' ', args)}";
        return Add(new ScheduledJob(displayName, (services, token) => RunCommandAsync(trimmed, args, services, token)) { CommandName = trimmed });
    }

    /// <summary>Schedules a console command by its type.</summary>
    /// <typeparam name="TCommand">The command type, annotated with <see cref="CommandSignatureAttribute"/>.</typeparam>
    /// <param name="arguments">Optional raw CLI arguments.</param>
    /// <returns>The entry, for frequency and constraints.</returns>
    public ScheduledJob Command<TCommand>(params string[] arguments)
        where TCommand : ICommand =>
        Command(CommandSignatureAttribute.Of(typeof(TCommand)).Name, arguments);

    /// <summary>Gets the name of a task with its number among the tasks of the same name, because each of them needs its own claim.</summary>
    public string KeyOf(ScheduledJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return $"{job.Name}:{jobs.Take(job.Position).Count(other => string.Equals(other.Name, job.Name, StringComparison.Ordinal))}";
    }

    private ScheduledJob Add(ScheduledJob entry)
    {
        entry.Position = jobs.Count;
        jobs.Add(entry);
        return entry;
    }

    private static Task RunCommandAsync(
        string command, string[] arguments, IServiceProvider? services, CancellationToken cancellationToken)
    {
        if (services?.GetService(typeof(IScheduledCommandRunner)) is not IScheduledCommandRunner runner)
            throw new InvalidOperationException($"No {nameof(IScheduledCommandRunner)} is registered to run '{command}'.");
        return runner.RunAsync(command, arguments, services, cancellationToken);
    }
}
