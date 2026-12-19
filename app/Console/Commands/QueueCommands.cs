using Larasharp.Host.Bootstrap;
using Larasharp.Platform.Configuration;
using Larasharp.Platform.Console;
using Larasharp.Platform.Console.Commands;
using Larasharp.Platform.Events;
using Larasharp.Platform.Queue;
using Larasharp.Platform.Queue.Workers;
using Larasharp.Platform.Scheduling;
using Larasharp.Platform.Support;
using System.Globalization;

namespace Larasharp.Host.Console.Commands;

internal static class QueueCommands
{
    internal static string Signature(string name) => name + (name switch
    {
        "make:migration" => " {name}",
        "queue:retry" or "queue:forget" => " {id}",
        "queue:prune-failed" => " {--hours=24}",
        "queue:work" => " {connection?} {--queue=} {--tries=1} {--backoff=0} {--timeout=60} {--sleep=3}" +
            " {--rest=0} {--max-jobs=0} {--max-time=0} {--stop-when-empty} {--once}",
        _ => "",
    });

    internal static async Task RunCommandAsync(string name, Arguments args, TextWriter output,
        ApplicationOptions options, string root)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = options.App.Environment,
            ContentRootPath = root,
        });
        builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Warning);
        builder.Services.AddSingleton<TimeProvider, Clock>();
        RuntimeSetup.Configure(builder, root, options);
        using var host = builder.Build();
        var token = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        await host.StartAsync(token).ConfigureAwait(false);
        try
        {
            var scope = host.Services.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var result = await DispatchCommandAsync(scope.ServiceProvider, name, args, output, token).ConfigureAwait(false);
                if (result != 0)
                    throw new InvalidOperationException(name);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static Task<int> DispatchCommandAsync(IServiceProvider services, string name, Arguments args,
        TextWriter output, CancellationToken token)
    {
        var queue = services.GetRequiredService<QueueManager>();
        if (name.StartsWith("queue:", StringComparison.Ordinal))
            return QueueCommandAsync(queue, name, args, output, token);
        var scheduler = services.GetRequiredService<Scheduler>();
        return name switch
        {
            "schedule:list" => JobCommands.ScheduleListAsync(scheduler, output, token),
            "schedule:run" => JobCommands.ScheduleRunAsync(scheduler, output, token),
            "schedule:work" => ScheduleWorkAsync(scheduler, token),
            "event:list" => JobCommands.EventListAsync(services.GetRequiredService<EventDispatcher>(), output, token),
            _ => throw new ArgumentException(name, nameof(name)),
        };
    }

    private static Task<int> QueueCommandAsync(QueueManager queue, string name, Arguments args,
        TextWriter output, CancellationToken token) =>
        name switch
        {
            "queue:work" => JobCommands.WorkAsync(queue, WorkOptions(args), token),
            "queue:restart" => JobCommands.RestartAsync(queue, output, token),
            "queue:failed" => JobCommands.FailedAsync(queue, output, token),
            "queue:retry" => JobCommands.RetryAsync(queue, [args.Get("id")!], output, output, token),
            "queue:forget" => JobCommands.ForgetAsync(queue, args.Get("id")!, output, output, token),
            "queue:flush" => JobCommands.PruneFailedAsync(queue, null, output, token),
            "queue:prune-failed" => JobCommands.PruneFailedAsync(queue, TimeSpan.FromHours(Number(args, "hours", 1)), output, token),
            _ => throw new ArgumentException(name, nameof(name)),
        };

    private static async Task<int> ScheduleWorkAsync(Scheduler scheduler, CancellationToken token)
    {
        await scheduler.WorkAsync(token).ConfigureAwait(false);
        return 0;
    }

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

    private static int Number(Arguments args, string key, int minimum = 0) =>
        int.TryParse(args.Get(key), NumberStyles.None, CultureInfo.InvariantCulture, out var result) && result >= minimum
            ? result : throw new ArgumentException(key, nameof(args));
}
