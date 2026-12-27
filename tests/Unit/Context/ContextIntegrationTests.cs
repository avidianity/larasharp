using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Context;
using Larasharp.Framework.Context.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Logging;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Http;
using Larasharp.Tests.Support.Queue;
using Microsoft.Extensions.Hosting;
using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Unit.Context;

public sealed class ContextIntegrationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LoggingMergesVisibleContextOnlyAndPreservesExplicitOverrides()
    {
        using var fixture = new Fixture();
        var context = new ContextRepository();
        var recorder = new RecordingLogDriver();
        var log = new Log(
            fixture.LogOptions,
            fixture.Clock,
            fixture.Files,
            new LogContext("req-1", "1.0.0", "", "actor"),
            exporter: null,
            executionContext: context);
        var channel = log.Build(recorder, Larasharp.Framework.Configuration.Severity.Debug);

        context
            .Add("tenant", "acme")
            .Add("retries", 3)
            .Add("rate", 2.5d)
            .Add("amount", 9.99m)
            .Add("active", true)
            .Add("empty", null)
            .Add("api_key", "raw-secret-key")
            .Add("secret_obj", new Secret("never-log"))
            .Add("nested", new Dictionary<string, object?> { ["region"] = "eu", ["password"] = "raw-pw" })
            .Push("trail", "start", new Secret("hidden-item"))
            .AddHidden("internal_token", "super-hidden-token")
            .AddHidden("tenant_secret", "never-in-logs");

        channel.WithContext("tenant", "local-override");
        await channel.WriteAsync(
            Larasharp.Framework.Configuration.Severity.Info,
            "order.placed",
            new Dictionary<string, object> { ["step"] = "charge" },
            Token);

        var entry = Assert.Single(recorder.Entries);
        Assert.DoesNotContain("super-hidden-token", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("never-in-logs", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("raw-secret-key", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("never-log", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("raw-pw", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden-item", entry.Json, StringComparison.Ordinal);

        var json = JsonNode.Parse(entry.Json)!.AsObject();
        var ctxObj = json["Context"]!.AsObject();
        Assert.Equal("local-override", ctxObj["tenant"]!.GetValue<string>());
        Assert.Equal("charge", ctxObj["step"]!.GetValue<string>());
        Assert.Equal(3, ctxObj["retries"]!.GetValue<long>());
        Assert.Equal(2.5d, ctxObj["rate"]!.GetValue<double>());
        Assert.Equal(9.99m, ctxObj["amount"]!.GetValue<decimal>());
        Assert.True(ctxObj["active"]!.GetValue<bool>());
        Assert.Null(ctxObj["empty"]);
        Assert.Equal("***", ctxObj["api_key"]!.GetValue<string>());
        Assert.Equal("***", ctxObj["secret_obj"]!.GetValue<string>());
        Assert.Equal("eu", ctxObj["nested"]!["region"]!.GetValue<string>());
        Assert.Equal("***", ctxObj["nested"]!["password"]!.GetValue<string>());
        Assert.Equal("start", ctxObj["trail"]![0]!.GetValue<string>());
        Assert.Equal("***", ctxObj["trail"]![1]!.GetValue<string>());
        Assert.False(ctxObj.ContainsKey("internal_token"));
        Assert.False(ctxObj.ContainsKey("tenant_secret"));

        // DI wiring resolves IContextRepository into Log automatically
        var services = new ServiceCollection()
            .AddSingleton(fixture.Config)
            .AddSingleton(fixture.Clock)
            .AddSingleton<IHostEnvironment>(new StubHostEnvironment(fixture.Root));
        new ContextServiceProvider().Register(services);
        new LoggingServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var diContext = scope.ServiceProvider.GetRequiredService<IContextRepository>();
        var diLog = scope.ServiceProvider.GetRequiredService<Log>().Build(recorder, Larasharp.Framework.Configuration.Severity.Debug);
        diContext.Add("di_key", "di_value").AddHidden("di_hidden", "secret_val");
        await diLog.InfoAsync("di.logged", Token);
        var diJson = recorder.Entries[^1].Json;
        Assert.Contains("\"di_key\":\"di_value\"", diJson, StringComparison.Ordinal);
        Assert.DoesNotContain("secret_val", diJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task QueuePropagatesVisibleAndHiddenContextAcrossSyncAndWorkerJobsWithIsolation()
    {
        var context = new ContextRepository();
        var observations = new ConcurrentQueue<JobObservation>();
        var registry = new JobRegistry().Add(typeof(ContextProbeJob));

        var wireDriver = new JsonRoundTripQueueDriver();
        var setup = new QueueSetup
        {
            Connections =
            [
                new QueueConnection("sync", new SyncQueueDriver()),
                new QueueConnection("array", wireDriver),
            ],
            Default = "array",
            Registry = registry,
            Atomics = new MemoryAtomicStore(new Clock()),
            Context = context,
            Services = new ServiceCollection()
                .AddSingleton<IContextRepository>(context)
                .AddSingleton(observations)
                .BuildServiceProvider(),
        };
        var queue = new QueueManager(setup);

        // 1. Empty context omits "context" from serialized JSON payload
        JobPayload? emptyPayload = null;
        var emptyDriver = new FakeQueueDriver
        {
            OnPush = payload =>
            {
                emptyPayload = payload;
                return Task.CompletedTask;
            },
        };
        var emptyQueue = new QueueManager(setup with { Connections = [new QueueConnection("array", emptyDriver)] });
        await emptyQueue.DispatchAsync(new ContextProbeJob("empty", false), Token);
        Assert.NotNull(emptyPayload);
        Assert.Null(emptyPayload.Context);
        var emptyJson = PayloadJson.Write(emptyPayload);
        Assert.DoesNotContain("\"context\"", emptyJson, StringComparison.Ordinal);

        // 2. SyncQueueDriver propagates visible + hidden and isolates mutations from caller
        context.Add("tenant", "sync-tenant").AddHidden("secret_key", "sync-secret").Push("steps", "caller");
        await queue.DispatchAsync(new ContextProbeJob("sync-job", false), new DispatchOptions { Connection = "sync" }, Token);
        Assert.True(observations.TryDequeue(out var syncObs));
        Assert.Equal("sync-tenant", syncObs.Tenant);
        Assert.Equal("sync-secret", syncObs.HiddenSecret);
        Assert.True(syncObs.HasCallerStep);
        Assert.False(context.Has("job_mutation"));
        Assert.False(context.StackContains("steps", "inside-job"));

        // 3. Async queue + JSON round-trip + sequential isolation (including after failing job)
        context.Flush();
        context.Add("tenant", "job-1-tenant").AddHidden("secret_key", "job-1-secret").Push("steps", "caller");
        await queue.DispatchAsync(new ContextProbeJob("job-1-fail", true), Token);

        context.Flush();
        context.Add("tenant", "job-2-tenant").AddHidden("secret_key", "job-2-secret");
        await queue.DispatchAsync(new ContextProbeJob("job-2-ok", false), Token);

        context.Flush();
        await queue.DispatchAsync(new ContextProbeJob("job-3-clean", false), Token);

        // Simulate real JSON wire round-trip by re-reading serialized payloads through Worker
        var worker = new Worker(queue, new WorkerOptions { Connection = "array", Tries = 1 });
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));

        var list = observations.ToArray();
        Assert.Equal(3, list.Length);

        Assert.Equal("job-1-fail", list[0].Label);
        Assert.Equal("job-1-tenant", list[0].Tenant);
        Assert.Equal("job-1-secret", list[0].HiddenSecret);
        Assert.True(list[0].HasCallerStep);

        Assert.Equal("job-2-ok", list[1].Label);
        Assert.Equal("job-2-tenant", list[1].Tenant);
        Assert.Equal("job-2-secret", list[1].HiddenSecret);
        Assert.False(list[1].HasCallerStep);
        Assert.False(list[1].HasPreviousMutation);

        Assert.Equal("job-3-clean", list[2].Label);
        Assert.Null(list[2].Tenant);
        Assert.Null(list[2].HiddenSecret);
        Assert.False(list[2].HasPreviousMutation);

        // Verify QueueSetup resolves IContextRepository from Services when Context property is omitted
        var fromServices = new QueueManager(setup with { Context = null });
        Assert.Same(context, fromServices.Runtime.Context);
    }

    [Fact]
    public async Task HttpMiddlewareIsolatesContextPerRequestAndRestoresOuterScope()
    {
        var context = new ContextRepository();
        var services = new ServiceCollection()
            .AddSingleton<IContextRepository>(context)
            .BuildServiceProvider();
        await using var _ = services.ConfigureAwait(false);

        context.Add("outer", "must-not-leak");
        var seenInReq1 = new List<string?>();
        var seenInReq2 = new List<string?>();

        var middleware = new ContextMiddleware(async httpContext =>
        {
            var repo = httpContext.RequestServices.GetRequiredService<IContextRepository>();
            var id = httpContext.Request.Path.Value!;
            var bucket = id == "/one" ? seenInReq1 : id == "/two" ? seenInReq2 : [];
            bucket.Add(repo.Get<string?>("outer"));
            bucket.Add(repo.Get<string?>("req_only"));
            repo.Add("req_only", id);
            repo.AddHidden("req_hidden", id);
            await Task.Yield();
            bucket.Add(repo.Get<string?>("req_only"));
            if (id == "/fail")
                throw new InvalidOperationException("request failed");
        });

        var req1 = new DefaultHttpContext { RequestServices = services };
        req1.Request.Path = "/one";
        await middleware.InvokeAsync(req1);

        var reqFail = new DefaultHttpContext { RequestServices = services };
        reqFail.Request.Path = "/fail";
        await Assert.ThrowsAsync<InvalidOperationException>(() => middleware.InvokeAsync(reqFail));

        var req2 = new DefaultHttpContext { RequestServices = services };
        req2.Request.Path = "/two";
        await middleware.InvokeAsync(req2);

        Assert.Equal([null, null, "/one"], seenInReq1);
        Assert.Equal([null, null, "/two"], seenInReq2);

        // Outer ambient context survived untouched and did not absorb request values
        Assert.Equal("must-not-leak", context.Get("outer"));
        Assert.False(context.Has("req_only"));
        Assert.False(context.HasHidden("req_hidden"));

        // Concurrent requests stay completely isolated
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var concurrentMiddleware = new ContextMiddleware(async httpContext =>
        {
            var repo = httpContext.RequestServices.GetRequiredService<IContextRepository>();
            var name = httpContext.Request.Path.Value!;
            repo.Add("id", name);
            if (name == "/a")
                await gate.Task.WaitAsync(Token).ConfigureAwait(true);
            else
                gate.SetResult();
            httpContext.Items["observed"] = repo.Get<string>("id");
        });
        var ctxA = new DefaultHttpContext { RequestServices = services };
        ctxA.Request.Path = "/a";
        var ctxB = new DefaultHttpContext { RequestServices = services };
        ctxB.Request.Path = "/b";
        await Task.WhenAll(concurrentMiddleware.InvokeAsync(ctxA), concurrentMiddleware.InvokeAsync(ctxB));
        Assert.Equal("/a", ctxA.Items["observed"]);
        Assert.Equal("/b", ctxB.Items["observed"]);

        // Passes through cleanly when IContextRepository is not registered
        var emptyServices = new ServiceCollection().BuildServiceProvider();
        await using var __ = emptyServices.ConfigureAwait(false);
        var passedThrough = false;
        var passthrough = new ContextMiddleware(_ =>
        {
            passedThrough = true;
            return Task.CompletedTask;
        });
        await passthrough.InvokeAsync(new DefaultHttpContext { RequestServices = emptyServices });
        Assert.True(passedThrough);

        Assert.Throws<ArgumentNullException>(() => ((IApplicationBuilder)null!).UseLarasharpContext());
    }

    [Fact]
    public async Task HttpFrameworkIsolatesContextAcrossRealHttpRequests()
    {
        var seen = new ConcurrentQueue<(string? Prior, string Current)>();
        var setup = new ApplicationBuilderOptions
        {
            Services = services => new ContextServiceProvider().Register(services),
            Middleware = app => app.Use(async (httpContext, next) =>
            {
                if (httpContext.Request.Path.StartsWithSegments("/context-probe", StringComparison.Ordinal))
                {
                    var repo = httpContext.RequestServices.GetRequiredService<IContextRepository>();
                    var prior = repo.Get<string?>("request_marker");
                    var marker = httpContext.Request.Query["marker"].ToString();
                    repo.Add("request_marker", marker);
                    seen.Enqueue((prior, repo.Get<string>("request_marker")));
                    httpContext.Response.StatusCode = StatusCodes.Status200OK;
                    await httpContext.Response.WriteAsync(marker, httpContext.RequestAborted).ConfigureAwait(false);
                    return;
                }
                await next().ConfigureAwait(false);
            }),
        };

        await using var app = TestApi.Create(setup);
        using var client = await app.StartClientAsync();
        using var first = await client.GetPathAsync("/context-probe?marker=alpha");
        using var second = await client.GetPathAsync("/context-probe?marker=beta");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("alpha", await first.Content.ReadAsStringAsync(Token));
        Assert.Equal("beta", await second.Content.ReadAsStringAsync(Token));
        Assert.Equal([(null, "alpha"), (null, "beta")], seen.ToArray());
    }

    private sealed class JsonRoundTripQueueDriver : IQueueDriver
    {
        public StoreReach Reach => StoreReach.Process;
        private readonly Queue<string> wire = new();

        public bool JoinsTransactions => false;

        public Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
        {
            wire.Enqueue(PayloadJson.Write(payload));
            return Task.CompletedTask;
        }

        public Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken)
        {
            if (wire.Count == 0)
                return Task.FromResult<ReservedJob?>(null);
            var json = wire.Dequeue();
            var deserialized = PayloadJson.Read(json);
            var reserved = deserialized with { Attempts = deserialized.Attempts + 1 };
            return Task.FromResult<ReservedJob?>(new ReservedJob(reserved, json, 0, DateTimeOffset.UnixEpoch));
        }

        public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<bool> DeleteOwnedAsync(ReservedJob job, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task ReleaseAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken)
        {
            wire.Enqueue(PayloadJson.Write(job.Payload));
            return Task.CompletedTask;
        }

        public Task PostponeAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
            ReleaseAsync(job, availableAt, cancellationToken);

        public Task<long> SizeAsync(string queue, CancellationToken cancellationToken) => Task.FromResult<long>(wire.Count);

        public Task ClearAsync(string queue, CancellationToken cancellationToken)
        {
            wire.Clear();
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLogDriver : ILogDriver
    {
        public List<LogEntry> Entries { get; } = [];

        public Task WriteAsync(LogEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class StubHostEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "TestApp";
        public string ContentRootPath { get; set; } = root;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private sealed record JobObservation(
        string Label,
        string? Tenant,
        string? HiddenSecret,
        bool HasCallerStep,
        bool HasPreviousMutation);

    private sealed class ContextProbeJob : Job
    {
        public ContextProbeJob() { }

        public ContextProbeJob(string label, bool shouldFail)
        {
            Label = label;
            ShouldFail = shouldFail;
        }

        public string Label { get; set; } = "";

        public bool ShouldFail { get; set; }

        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
        {
            var repo = context.Services!.GetRequiredService<IContextRepository>();
            var observations = context.Services!.GetRequiredService<ConcurrentQueue<JobObservation>>();
            observations.Enqueue(new JobObservation(
                Label,
                repo.Get<string?>("tenant"),
                repo.GetHidden<string?>("secret_key"),
                repo.StackContains("steps", "caller"),
                repo.Has("job_mutation")));
            repo.Add("job_mutation", Label);
            repo.Push("steps", "inside-job");
            if (ShouldFail)
                throw new InvalidOperationException("probe failure");
            return Task.CompletedTask;
        }
    }
}
