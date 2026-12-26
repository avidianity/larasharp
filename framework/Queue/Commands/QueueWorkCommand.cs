using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Queue.Workers;
using System.Globalization;

namespace Larasharp.Framework.Queue.Commands;

[CommandSignature(
    "queue:work {connection?} {--queue=} {--tries=1} {--backoff=0} {--timeout=60} {--sleep=3}" +
    " {--rest=0} {--max-jobs=0} {--max-time=0} {--stop-when-empty} {--once} {--force}",
    "Process jobs until stopped or a limit is reached.")]
internal sealed class QueueWorkCommand(QueueManager queue) : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        CommandCheck.SucceedsAsync(JobCommands.WorkAsync(queue, WorkOptions(arguments), cancellationToken));

    private static WorkerOptions WorkOptions(Arguments args)
    {
        var maxJobs = QueueArguments.Number(args, "max-jobs");
        return new()
        {
            Connection = args.Get("connection"),
            Queues = args.Get("queue")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [],
            Tries = QueueArguments.Number(args, "tries"),
            Backoff = Backoff(args),
            Timeout = TimeSpan.FromSeconds(QueueArguments.Number(args, "timeout", 1)),
            Sleep = TimeSpan.FromSeconds(QueueArguments.Number(args, "sleep")),
            Rest = TimeSpan.FromSeconds(QueueArguments.Number(args, "rest")),
            MaxJobs = args.Has("once") ? 1 : maxJobs,
            MaxTime = TimeSpan.FromSeconds(QueueArguments.Number(args, "max-time")),
            StopWhenEmpty = args.Has("once") || args.Has("stop-when-empty"),
            Force = args.Has("force"),
        };
    }

    private static TimeSpan[] Backoff(Arguments args)
    {
        var raw = args.Get("backoff");
        if (string.IsNullOrWhiteSpace(raw))
            throw new ArgumentException("backoff", nameof(args));
        return [.. raw.Split(',', StringSplitOptions.TrimEntries).Select(part =>
            int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
                ? TimeSpan.FromSeconds(seconds)
                : throw new ArgumentException("backoff", nameof(args)))];
    }
}
