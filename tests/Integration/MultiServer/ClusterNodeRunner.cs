using System.Diagnostics;
using System.Security.Claims;
using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Broadcasting.Server;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Framework.Scheduling;
using Larasharp.Tests.Support.Http;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Larasharp.Tests.Integration.MultiServer;

internal static class ClusterNodeRunner
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length < 3)
            return 2;

        _ = Task.Run(EndWithTheTestAsync);
        var root = args[0];
        var nodeName = args[1];
        var proofPrefix = args[2];
        Environment.SetEnvironmentVariable("PROOF_NODE_NAME", nodeName);
        Environment.SetEnvironmentVariable("PROOF_PREFIX", proofPrefix);

        var setup = new ApplicationBuilderOptions
        {
            Services = services =>
            {
                TestRoutes.Controllers(typeof(ClusterProofController))(services);
                services.AddTransient(p => new ClusterProofController(
                    p.GetRequiredService<QueueManager>(),
                    p.GetRequiredService<CacheStore>()));
                services.AddSingleton(JobDiscovery.Discover(typeof(Application).Assembly, typeof(ClusterProofJob).Assembly));
            },
            Middleware = pipeline =>
            {
                pipeline.UseWebSockets();
                pipeline.Use(ApplyProofUserAsync);
                pipeline.UseBroadcastingSocketId();
            },
        };

        var app = Application.Configure().CreateWeb(["--urls", "http://127.0.0.1:0"], setup, root);
        await using (app.ConfigureAwait(false))
        {
            ConfigureProofHost(app, nodeName, proofPrefix);
            await app.StartAsync().ConfigureAwait(false);

            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var loopCts = CancellationTokenSource.CreateLinkedTokenSource(app.Lifetime.ApplicationStopping);
            var workerTask = RunWorkerLoopAsync(app.Services, loopCts.Token);
            var schedulerTask = RunSchedulerLoopAsync(app.Services, loopCts.Token);

            await Console.Out.WriteLineAsync($"READY {address}").ConfigureAwait(false);
            await Console.Out.FlushAsync().ConfigureAwait(false);

            var shutdownTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = app.Lifetime.ApplicationStopping.Register(() => shutdownTcs.TrySetResult());
            await shutdownTcs.Task.ConfigureAwait(false);
            await loopCts.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(workerTask, schedulerTask).ConfigureAwait(false);
        }
        return 0;
    }

    private static void ConfigureProofHost(WebApplication app, string nodeName, string proofPrefix)
    {
        app.Services.GetRequiredService<JobRegistry>().Add(typeof(ClusterProofJob));
        var channels = app.Services.GetRequiredService<IBroadcastChannelRegistry>();
        channels.Channel("proof.{room}", (user, _, _) => Task.FromResult<object?>(new
        {
            id = user.FindFirstValue(ClaimTypes.NameIdentifier),
            name = user.Identity?.Name,
        }));

        var schedule = app.Services.GetRequiredService<Schedule>();
        var redis = app.Services.GetRequiredService<IRedisManager>().Connection();
        schedule.Call("proof-tick", async _ =>
        {
            var tickSecond = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 2 * 2;
            await redis.ListPushRightAsync($"{proofPrefix}:sched:ticks", $"{tickSecond}:{nodeName}").ConfigureAwait(false);
        }).EveryTwoSeconds().OnOneServer();

        app.MapBroadcastingAuth();
        app.MapBroadcastingWebSockets();
    }

    private static Task ApplyProofUserAsync(HttpContext context, RequestDelegate next)
    {
        var token = context.Request.Headers.Authorization.ToString();
        if (token.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            var id = token["Bearer ".Length..].Trim();
            if (!string.IsNullOrEmpty(id))
            {
                var claims = new[] { new Claim(ClaimTypes.NameIdentifier, id), new Claim(ClaimTypes.Name, $"User-{id}") };
                context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
            }
        }
        return next(context);
    }

    /// <summary>Ends this process with the test that started it, because its own session keeps it out of reach of a stopped check.</summary>
    private static async Task EndWithTheTestAsync()
    {
        while (await Console.In.ReadLineAsync().ConfigureAwait(false) is not null) { }
        using var self = Process.GetCurrentProcess();
        self.Kill();
    }

    private static async Task RunWorkerLoopAsync(IServiceProvider services, CancellationToken token)
    {
        try
        {
            using var scope = services.CreateScope();
            var queue = scope.ServiceProvider.GetRequiredService<QueueManager>();
            var worker = new Worker(queue, new WorkerOptions
            {
                Timeout = TimeSpan.FromSeconds(5),
                Sleep = TimeSpan.FromMilliseconds(100),
                Tries = 3,
            });
            await worker.RunAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await Console.Error.WriteLineAsync($"WORKER_ERR: {ex}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task RunSchedulerLoopAsync(IServiceProvider services, CancellationToken token)
    {
        try
        {
            using var scope = services.CreateScope();
            var scheduler = scope.ServiceProvider.GetRequiredService<Scheduler>();
            await scheduler.WorkAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await Console.Error.WriteLineAsync($"SCHED_ERR: {ex}".AsMemory(), CancellationToken.None).ConfigureAwait(false);
        }
    }
}
