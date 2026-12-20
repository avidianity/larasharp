using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;

namespace Larasharp.App.Console.Commands.Queue;

internal sealed class QueueWorkCommand(string root) : QueueCommand(root,
    "queue:work {connection?} {--queue=} {--tries=1} {--backoff=0} {--timeout=60} {--sleep=3}" +
    " {--rest=0} {--max-jobs=0} {--max-time=0} {--stop-when-empty} {--once}")
{
    protected override Task ExecuteAsync(QueueManager service, Arguments arguments, TextWriter output, CancellationToken token) =>
        CheckAsync(JobCommands.WorkAsync(service, WorkOptions(arguments), token));

    private static WorkerOptions WorkOptions(Arguments args) => new()
    {
        Connection = args.Get("connection"),
        Queues = args.Get("queue")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [],
        Tries = Number(args, "tries"),
        Backoff = [TimeSpan.FromSeconds(Number(args, "backoff"))],
        Timeout = TimeSpan.FromSeconds(Number(args, "timeout", 1)),
        Sleep = TimeSpan.FromSeconds(Number(args, "sleep")),
        Rest = TimeSpan.FromSeconds(Number(args, "rest")),
        MaxJobs = args.Has("once") ? 1 : Number(args, "max-jobs"),
        MaxTime = TimeSpan.FromSeconds(Number(args, "max-time")),
        StopWhenEmpty = args.Has("once") || args.Has("stop-when-empty"),
    };
}
