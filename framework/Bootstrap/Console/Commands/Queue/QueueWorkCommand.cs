using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;
using System.Globalization;

namespace Larasharp.Framework.Bootstrap.Console.Commands.Queue;

[CommandSignature(
    "queue:work {connection?} {--queue=} {--tries=1} {--backoff=0} {--timeout=60} {--sleep=3}" +
    " {--rest=0} {--max-jobs=0} {--max-time=0} {--stop-when-empty} {--once} {--force}",
    "Process jobs until stopped or a limit is reached.")]
internal sealed class QueueWorkCommand(string root) : QueueCommand(root)
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(JobCommands.WorkAsync(service, WorkOptions(arguments), token));

    private static WorkerOptions WorkOptions(Arguments args)
    {
        var maxJobs = Number(args, "max-jobs");
        return new()
        {
            Connection = args.Get("connection"),
            Queues = args.Get("queue")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [],
            Tries = Number(args, "tries"),
            Backoff = Backoff(args),
            Timeout = TimeSpan.FromSeconds(Number(args, "timeout", 1)),
            Sleep = TimeSpan.FromSeconds(Number(args, "sleep")),
            Rest = TimeSpan.FromSeconds(Number(args, "rest")),
            MaxJobs = args.Has("once") ? 1 : maxJobs,
            MaxTime = TimeSpan.FromSeconds(Number(args, "max-time")),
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
