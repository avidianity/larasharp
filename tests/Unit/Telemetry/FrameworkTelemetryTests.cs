using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Database;
using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Mail;
using Larasharp.Framework.Mail.Transports;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Messages;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Queue;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Telemetry;

public sealed class FrameworkTelemetryTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task QueuePropagatesW3CTraceContextAndRecordsErrorSpans()
    {
        using var capture = new TelemetryCapture("Larasharp.Queue", "Larasharp.Tests.Caller");
        using var callerSource = new ActivitySource("Larasharp.Tests.Caller");

        JobPayload? pushedPayload = null;
        var driver = new FakeQueueDriver { OnPush = payload => { pushedPayload = payload; return Task.CompletedTask; } };
        var registry = new JobRegistry().Add(typeof(TelemetryProbeJob));
        var queue = CreateQueue(
            "fake",
            [
                new("fake", driver) { Queue = "telemetry-q" },
                new("sync", new SyncQueueDriver()) { Queue = "sync-q" },
                new("null", new NullQueueDriver()) { Queue = "null-q" },
            ],
            registry);

        ActivityTraceId rootTraceId;
        ActivitySpanId rootSpanId;
        using (var caller = callerSource.StartActivity("http.request"))
        {
            Assert.NotNull(caller);
            caller.TraceStateString = "tenant=acme";
            rootTraceId = caller.TraceId;
            rootSpanId = caller.SpanId;
            Assert.True(await queue.DispatchAsync(new TelemetryProbeJob { Label = "ok" }, Token));
        }

        Assert.NotNull(pushedPayload);
        Assert.False(string.IsNullOrWhiteSpace(pushedPayload.TraceParent));
        Assert.Equal("tenant=acme", pushedPayload.TraceState);

        var producer = capture.FindActivity("queue.publish telemetry-q", a => a.TraceId == rootTraceId);
        Assert.Equal(ActivityKind.Producer, producer.Kind);
        Assert.Equal(rootSpanId, producer.ParentSpanId);
        Assert.Equal(producer.Id, pushedPayload.TraceParent);

        var legacy = PayloadJson.Read("""{"attempts":0,"id":"01944c2e-5b9a-7000-8000-000000000001","job":"legacy","data":"{}"}""");
        Assert.Null(legacy.TraceParent);
        Assert.Null(legacy.TraceState);

        Assert.Null(Activity.Current);
        var worker = new Worker(queue, new WorkerOptions { Connection = "fake", Tries = 1 });
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));

        var consumer = capture.FindActivity("queue.process telemetry-q", a => a.TraceId == rootTraceId);
        Assert.Equal(ActivityKind.Consumer, consumer.Kind);
        Assert.Equal(rootTraceId, consumer.TraceId);
        Assert.Equal(producer.SpanId, consumer.ParentSpanId);
        Assert.Equal("tenant=acme", consumer.TraceStateString);
        Assert.Equal(1, consumer.GetTagItem("queue.attempt"));

        var transaction = new DeferredTransaction();
        using (AmbientTransaction.Enter(transaction))
        {
            using var deferredRoot = callerSource.StartActivity("tx.dispatch");
            Assert.True(await queue.DispatchAsync(
                new TelemetryProbeJob { Label = "deferred" },
                new DispatchOptions { AfterCommit = true },
                Token));
        }
        await transaction.FlushAsync(Token);
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));

        foreach (var target in new[] { "null", "sync" })
            Assert.True(await queue.DispatchAsync(new TelemetryProbeJob { Label = target }, new DispatchOptions { Connection = target }, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            queue.DispatchAsync(new TelemetryProbeJob { Label = "sync-boom", Throw = true }, new DispatchOptions { Connection = "sync" }, Token));

        await queue.DispatchAsync(new TelemetryProbeJob { Label = "worker-boom", Throw = true }, Token);
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));

        await queue.DispatchAsync(new TelemetryProbeJob { Label = "explicit-fail", FailExplicitly = true }, Token);
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));

        var badPayload = new JobPayload { Id = Guid.NewGuid(), Job = "unknown.job", Data = "{}", Queue = "telemetry-q" };
        await driver.PushAsync(badPayload, TimeSpan.Zero, Token);
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));

        var exhaustedPayload = new JobPayload { Id = Guid.NewGuid(), Job = JobRegistry.NameOf(typeof(TelemetryProbeJob)), Data = "{}", Queue = "telemetry-q", Attempts = 1, MaxTries = 1 };
        await driver.PushAsync(exhaustedPayload, TimeSpan.Zero, Token);
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));

        var slowQueue = CreateQueue("fake", [new("fake", driver) { Queue = "telemetry-q", RetryAfter = TimeSpan.FromSeconds(30) }], registry);
        await slowQueue.DispatchAsync(new TelemetryProbeJob { Label = "timeout", WaitForCancellation = true }, Token);
        var fastWorker = new Worker(slowQueue, new WorkerOptions { Connection = "fake", Timeout = TimeSpan.FromMilliseconds(20), Tries = 1 });
        Assert.Equal(JobOutcome.TimedOut, await fastWorker.RunNextAsync(Token));

        var brokenDriver = new FakeQueueDriver { OnPush = _ => throw new IOException("broker down") };
        var brokenQueue = CreateQueue("broken", [new("broken", brokenDriver)], registry);
        await Assert.ThrowsAsync<IOException>(() => brokenQueue.DispatchAsync(new TelemetryProbeJob { Label = "push-fail" }, Token));

        Assert.Contains(capture.Activities, a => a.DisplayName == "queue.publish default" && a.Status == ActivityStatusCode.Error);
        Assert.Contains(capture.Activities, a => a.DisplayName == "queue.process telemetry-q" && a.Status == ActivityStatusCode.Error);
        Assert.True(capture.SumLong("queue.jobs.queued") >= 4);
        Assert.True(capture.SumLong("queue.jobs.processed") >= 2);
        Assert.True(capture.SumLong("queue.jobs.failed") >= 4);
    }

    [Fact]
    public async Task CacheRecordsSpansHitsMissesWritesDeletesAndErrors()
    {
        var scope = $"cache-{Guid.NewGuid():N}";
        using var capture = new TelemetryCapture("Larasharp.Cache");
        using var backend = new ArrayCache();
        var store = new CacheStore(backend, scope, () => FixedNow);

        Assert.Null(await store.GetAsync("missing", TestContext.Current.CancellationToken));
        await store.PutAsync("alpha", "v1", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.Equal("v1", await store.GetAsync("alpha", TestContext.Current.CancellationToken));
        Assert.True(await store.AddAsync("beta", "v2", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
        Assert.False(await store.AddAsync("beta", "v3", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
        Assert.Equal(1, await store.IncrementAsync("counter", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
        Assert.True(await store.ForgetAsync("alpha", TestContext.Current.CancellationToken));
        var owner = await store.AcquireAsync("resource", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.NotNull(owner);
        Assert.True(await store.ReleaseAsync("resource", owner, TestContext.Current.CancellationToken));
        await store.ClearAsync(TestContext.Current.CancellationToken);

        var failingStore = new CacheStore(new ThrowingCacheDriver(), scope, () => FixedNow);
        await Assert.ThrowsAsync<IOException>(() => failingStore.GetAsync("broken", TestContext.Current.CancellationToken));

        Assert.Equal(1, capture.SumLong("cache.hits", "cache.scope", scope));
        Assert.Equal(1, capture.SumLong("cache.misses", "cache.scope", scope));
        Assert.Equal(4, capture.SumLong("cache.writes", "cache.scope", scope));
        Assert.Equal(3, capture.SumLong("cache.deletes", "cache.scope", scope));
        Assert.Contains(capture.Activities, a => a.DisplayName == "cache.get" && Equals(a.GetTagItem("cache.scope"), scope) && Equals(a.GetTagItem("cache.hit"), true));
        Assert.Contains(capture.Activities, a => a.DisplayName == "cache.add" && Equals(a.GetTagItem("cache.namespace"), "locks"));
        Assert.Contains(capture.Activities, a => a.DisplayName == "cache.get" && a.Status == ActivityStatusCode.Error);
    }

    [Fact]
    public async Task DatabaseRecordsSpansMetricsAndNeverLogsParameterValues()
    {
        using var capture = new TelemetryCapture("Larasharp.Database");
        using var source = new FakeDbDataSource("telemetry")
        {
            ScalarProvider = _ => 42,
            RowsProvider = _ => ["row-a", "row-b"],
        };
        var driver = new FakeDbDataSource.FakeDriver((_, _) => source);
        var db = new DatabaseConnection("telemetry", driver, source, ownsSources: false);
        await using var dbLifetime = db.ConfigureAwait(true);
        const string secret = "super-secret-token-98765";

        Assert.Equal(1, await db.ExecuteAsync($"insert into secrets values ({secret})", Token));
        Assert.Equal(42, await db.ScalarAsync<int>($"select count(*) from secrets where token = {secret}", Token));
        var rows = await db.QueryAsync($"select name from secrets where token = {secret}", reader => reader.GetString(0), Token);
        Assert.Equal(2, rows.Count);
        Assert.Equal(2, (await db.ExecuteBatchAsync([SqlQuery.From($"update secrets set a = {1}"), SqlQuery.From($"update secrets set b = {2}")], Token)).Length);
        var multi = await db.QueryMultipleAsync(
            (IReadOnlyList<SqlQuery>)[SqlQuery.From($"select {1}"), SqlQuery.From($"select {2}")],
            async (grid, ct) => (await grid.ReadAsync(r => r.GetString(0), ct).ConfigureAwait(false)).Count,
            Token);
        Assert.Equal(0, multi);
        var streamed = new List<string>();
        await foreach (var item in db.StreamAsync($"select name from secrets where token = {secret}", reader => reader.GetString(0), Token).ConfigureAwait(true))
            streamed.Add(item);
        Assert.Equal(2, streamed.Count);

        source.FailureProvider = _ => new InvalidOperationException("db failed");
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.ScalarAsync<int>($"select {1}", Token));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in db.StreamAsync($"select {1}", r => r.GetString(0), Token).ConfigureAwait(true))
            {
            }
        });

        Assert.True(capture.SumLong("db.client.queries") >= 8);
        Assert.True(capture.CountDouble("db.client.operation.duration") >= 8);
        Assert.Contains(capture.Activities, a => a.DisplayName == "db.nonquery" && Equals(a.GetTagItem("db.parameter.count"), 1));
        Assert.Contains(capture.Activities, a => a.DisplayName == "db.batch" && Equals(a.GetTagItem("db.batch.size"), 2));
        Assert.Contains(capture.Activities, a => a.DisplayName == "db.stream" && a.Status == ActivityStatusCode.Error);
        Assert.DoesNotContain(capture.Activities, a => a.TagObjects.Any(tag => tag.Value?.ToString()?.Contains(secret, StringComparison.Ordinal) == true));
    }

    [Fact]
    public async Task SchedulingRecordsExecutedSkippedAndFailedTasks()
    {
        var prefix = $"sched-{Guid.NewGuid():N}";
        using var capture = new TelemetryCapture("Larasharp.Scheduling");
        var clock = new Clock();
        clock.Freeze(FixedNow);
        var queue = CreateSyncQueue(time: clock);
        var schedule = new Schedule();
        schedule.Call($"{prefix}-ok", (_, _) => Task.CompletedTask).EveryMinute();
        schedule.Call($"{prefix}-skip", (_, _) => Task.CompletedTask).EveryMinute().When(() => false);
        schedule.Call($"{prefix}-fail", (_, _) => throw new InvalidOperationException("task boom")).EveryMinute();

        var scheduler = new Scheduler(schedule, queue);
        var runs = await scheduler.RunAsync(Token);
        Assert.Equal(3, runs.Count);

        Assert.Equal(1, capture.SumLong("scheduling.tasks.executed", "scheduling.task", $"{prefix}-ok"));
        Assert.Equal(1, capture.SumLong("scheduling.tasks.skipped", "scheduling.task", $"{prefix}-skip"));
        Assert.Equal(1, capture.SumLong("scheduling.tasks.failed", "scheduling.task", $"{prefix}-fail"));
        Assert.True(capture.CountDouble("scheduling.task.duration") >= 2);
        Assert.Contains(capture.Activities, a => a.DisplayName == $"schedule.task {prefix}-skip" && Equals(a.GetTagItem("scheduling.skipped"), true));
        Assert.Contains(capture.Activities, a => a.DisplayName == $"schedule.task {prefix}-fail" && a.Status == ActivityStatusCode.Error);
    }

    [Fact]
    public async Task MailRecordsSentCancelledAndFailedDeliveries()
    {
        using var capture = new TelemetryCapture("Larasharp.Mail");
        var email = new Email("user@example.com", "Hello", "Body") { Cc = ["cc@example.com"] };

        var arrayTransport = new ArrayMailTransport();
        await arrayTransport.SendAsync(email, Token);

        var events = new EventDispatcher(CreateSyncQueue());
        events.Listen<MailSending>(sending => sending.Cancel());
        var services = new ServiceCollection().AddSingleton<IEventDispatcher>(events).BuildServiceProvider();
        await using var serviceLifetime = services.ConfigureAwait(true);
        var cancelTransport = new ArrayMailTransport { Scopes = services.GetRequiredService<IServiceScopeFactory>() };
        await cancelTransport.SendAsync(email, Token);

        var failingTransport = new FailingMailTransport();
        await Assert.ThrowsAsync<IOException>(() => failingTransport.SendAsync(email, Token));

        Assert.True(capture.SumLong("mail.sent", "mail.transport", nameof(ArrayMailTransport)) >= 1);
        Assert.Equal(1, capture.SumLong("mail.failed", "mail.transport", nameof(FailingMailTransport)));
        Assert.True(capture.CountDouble("mail.duration") >= 2);
        capture.AssertTag("mail.send", "mail.recipient.count", 2);
        capture.AssertTag("mail.send", "mail.cancelled", true);
        capture.AssertError("mail.send");
    }

    [Fact]
    public async Task NotificationsRecordSentSkippedAndFailedDispatches()
    {
        using var capture = new TelemetryCapture("Larasharp.Notifications");
        var services = new ServiceCollection().AddSingleton<INotificationTransport>(new ArrayTransport()).BuildServiceProvider();
        await using var serviceLifetime = services.ConfigureAwait(true);
        var notifier = new Notifier(CreateSyncQueue(services: services), new DispatchOptions());
        var recipient = new Recipient("user-1") { Email = "user@example.com" };

        await notifier.SendNowAsync(recipient, new SampleNotification(shouldSend: true, channels: [Notification.Mail]), Token);
        await notifier.SendNowAsync(recipient, new SampleNotification(shouldSend: false, channels: [Notification.Mail]), Token);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            notifier.SendNowAsync(recipient, new SampleNotification(shouldSend: true, channels: ["unknown"]), Token));

        Assert.True(capture.SumLong("notifications.sent", "notification.type", nameof(SampleNotification)) >= 1);
        Assert.Equal(1, capture.SumLong("notifications.failed", "notification.channel", "unknown"));
        capture.AssertTag("notification.send mail", "notification.skipped", true);
        capture.AssertError("notification.send unknown");
    }

    [Fact]
    public async Task EventsRecordDispatchedAndListenerFailures()
    {
        using var capture = new TelemetryCapture("Larasharp.Events");
        var dispatcher = new EventDispatcher(CreateSyncQueue());
        dispatcher.Listen<TelemetryDomainEvent>(ev =>
        {
            if (ev.Fail)
                throw new InvalidOperationException("listener boom");
        });

        await dispatcher.DispatchAsync(new TelemetryDomainEvent(Fail: false), Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.DispatchAsync(new TelemetryDomainEvent(Fail: true), Token));

        Assert.Equal(2, capture.SumLong("events.dispatched", "event.name", nameof(TelemetryDomainEvent)));
        Assert.Equal(1, capture.SumLong("events.listener.failed", "event.name", nameof(TelemetryDomainEvent)));
        Assert.Contains(capture.Activities, a => a.DisplayName == $"event.dispatch {nameof(TelemetryDomainEvent)}" && a.Status == ActivityStatusCode.Error);
    }

    [Fact]
    public async Task FilesystemRecordsOperationsAndErrors()
    {
        using var capture = new TelemetryCapture("Larasharp.Filesystem");
        var key = new byte[32];
        var disk = new StorageDisk(new MemoryStorage(), new Uri("https://files.example.test/"), key, () => FixedNow);

        using var payload = new MemoryStream(Encoding.UTF8.GetBytes("hello"));
        await disk.PutAsync("docs/hello.txt", payload, Visibility.Private, Token);
        Assert.True(await disk.ExistsAsync("docs/hello.txt", Token));
        using (var read = await disk.GetAsync("docs/hello.txt", Token))
            Assert.NotNull(read);
        Assert.True(await disk.DeleteAsync("docs/hello.txt", Token));

        var brokenDisk = new StorageDisk(new FailingFilesystemDriver(), new Uri("https://files.example.test/"), key, () => FixedNow);
        await Assert.ThrowsAsync<IOException>(() => brokenDisk.ExistsAsync("docs/missing.txt", Token));

        Assert.True(capture.SumLong("filesystem.operations", "filesystem.driver", nameof(MemoryStorage)) >= 4);
        Assert.Equal(1, capture.SumLong("filesystem.errors", "filesystem.driver", nameof(FailingFilesystemDriver)));
        Assert.Contains(capture.Activities, a => a.DisplayName == "filesystem.put" && Equals(a.GetTagItem("filesystem.driver"), nameof(MemoryStorage)));
        Assert.Contains(capture.Activities, a => a.DisplayName == "filesystem.exists" && a.Status == ActivityStatusCode.Error);
    }

    [Theory]
    [InlineData("serve")]
    [InlineData("queue:work")]
    [InlineData("schedule:work")]
    public async Task LongRunningCommandsKeepMetricsWithoutAnOuterSpan(string name)
    {
        using var capture = new TelemetryCapture(ConsoleTelemetry.SourceName);
        var registry = new CommandRegistry();
        registry.Register(name, "Run until stopped.", _ => Task.FromResult(CommandExitCodes.Success));

        var result = await registry.CallAsync(name, cancellationToken: Token);

        Assert.Equal(CommandExitCodes.Success, result.ExitCode);
        Assert.DoesNotContain(capture.Activities, activity => activity.DisplayName == $"console.command {name}");
        Assert.True(capture.SumLong("console.commands.executed", "console.command", name) >= 1);
    }

    [Theory]
    [InlineData("once", "true", true)]
    [InlineData("stop-when-empty", "true", true)]
    [InlineData("max-jobs", "2", true)]
    [InlineData("max-time", "10", true)]
    [InlineData("max-time", "0", false)]
    [InlineData("max-jobs", "0", false)]
    public async Task OnlyBoundedWorkersOpenACommandSpan(string option, string value, bool bounded)
    {
        using var capture = new TelemetryCapture(ConsoleTelemetry.SourceName);
        var arguments = new Arguments();
        arguments.Add(option, value);
        var parent = Activity.Current;

        await ConsoleTelemetry.ExecuteAsync("queue:work", arguments, () =>
        {
            Assert.Equal(bounded, Activity.Current != parent);
            return Task.FromResult(CommandExitCodes.Success);
        });
    }

    [Theory]
    [InlineData(true, "--max-jobs=2")]
    [InlineData(true, "--max-jobs", "2")]
    [InlineData(false, "--max-jobs=0")]
    [InlineData(true, "--once")]
    [InlineData(false)]
    public async Task WorkerSpanUsesParsedCommandLineLimits(bool bounded, params string[] tokens)
    {
        using var capture = new TelemetryCapture(ConsoleTelemetry.SourceName);
        var signature = new QueueServiceProvider().Commands.Single(entry => entry.Signature.Name == "queue:work").Signature;
        var registry = new CommandRegistry();
        var parent = Activity.Current;
        var ran = false;
        registry.Register(signature.Signature, signature.Description, context =>
            ConsoleTelemetry.ExecuteAsync(signature.Name, context.Arguments, () =>
            {
                ran = true;
                Assert.Equal(bounded, Activity.Current != parent);
                return Task.FromResult(CommandExitCodes.Success);
            }), new CommandOptions { RecordsOwnTelemetry = true });

        var result = await registry.CallAsync(signature.Name, tokens, cancellationToken: Token);

        Assert.True(result.Succeeded, result.Error);
        Assert.True(ran);
    }

    [Fact]
    public async Task ConsoleRecordsRegistryAndRunnerExecutionsAndFailures()
    {
        var prefix = $"cmd-{Guid.NewGuid():N}";
        using var capture = new TelemetryCapture("Larasharp.Console");

        var registry = new CommandRegistry();
        registry.Register($"{prefix}:ok", "Succeeds.", _ => Task.FromResult(CommandExitCodes.Success));
        registry.Register($"{prefix}:fail", "Returns failure.", _ => Task.FromResult(CommandExitCodes.Failure));
        registry.Register($"{prefix}:throw", "Throws.", _ => Task.FromException<int>(new InvalidOperationException("cli boom")));

        Assert.Equal(CommandExitCodes.Success, (await registry.CallAsync($"{prefix}:ok", cancellationToken: Token)).ExitCode);
        Assert.Equal(CommandExitCodes.Failure, (await registry.CallAsync($"{prefix}:fail", cancellationToken: Token)).ExitCode);
        await Assert.ThrowsAsync<InvalidOperationException>(() => registry.CallAsync($"{prefix}:throw", cancellationToken: Token));

        var services = new ServiceCollection()
            .AddSingleton(new ProbeConsoleCommand())
            .BuildServiceProvider();
        await using var serviceLifetime = services.ConfigureAwait(true);
        var runner = new ConsoleCommandRunner([typeof(ProbeConsoleCommand)]);
        var runnerResult = await runner.CallAsync("telemetry:probe", [], services, cancellationToken: Token);
        Assert.Equal(CommandExitCodes.Success, runnerResult.ExitCode);

        Assert.Equal(1, capture.SumLong("console.commands.executed", "console.command", $"{prefix}:ok"));
        Assert.Equal(1, capture.SumLong("console.commands.failed", "console.command", $"{prefix}:fail"));
        Assert.Equal(1, capture.SumLong("console.commands.failed", "console.command", $"{prefix}:throw"));
        Assert.Equal(1, capture.SumLong("console.commands.executed", "console.command", "telemetry:probe"));
        Assert.True(capture.CountDouble("console.command.duration") >= 4);
        Assert.Contains(capture.Activities, a => a.DisplayName == $"console.command {prefix}:fail" && a.Status == ActivityStatusCode.Error);
        Assert.Contains(capture.Activities, a => a.DisplayName == $"console.command {prefix}:throw" && a.Status == ActivityStatusCode.Error);
    }

    private static QueueManager CreateSyncQueue(TimeProvider? time = null, IServiceProvider? services = null) =>
        CreateQueue("sync", [new("sync", new SyncQueueDriver())], new JobRegistry(), time, services);

    private static QueueManager CreateQueue(
        string defaultConnection,
        IReadOnlyList<QueueConnection> connections,
        JobRegistry registry,
        TimeProvider? time = null,
        IServiceProvider? services = null)
    {
        var clock = time ?? TimeProvider.System;
        return new QueueManager(new QueueSetup
        {
            Default = defaultConnection,
            Connections = connections,
            Registry = registry,
            Time = clock,
            Atomics = new MemoryAtomicStore(clock),
            Services = services,
        });
    }

    private sealed class TelemetryCapture : IDisposable
    {
        private readonly ActivityListener activityListener;
        private readonly MeterListener meterListener;
        private readonly ConcurrentQueue<(string Name, long Value, KeyValuePair<string, object?>[] Tags)> longMetrics = new();
        private readonly ConcurrentQueue<(string Name, double Value, KeyValuePair<string, object?>[] Tags)> doubleMetrics = new();

        public TelemetryCapture(params string[] names)
        {
            var set = new HashSet<string>(names, StringComparer.Ordinal);
            activityListener = new ActivityListener
            {
                ShouldListenTo = source => set.Contains(source.Name),
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => Activities.Enqueue(activity),
            };
            ActivitySource.AddActivityListener(activityListener);

            meterListener = new MeterListener
            {
                InstrumentPublished = (instrument, listener) =>
                {
                    if (set.Contains(instrument.Meter.Name))
                        listener.EnableMeasurementEvents(instrument);
                },
            };
            meterListener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) =>
                longMetrics.Enqueue((instrument.Name, measurement, tags.ToArray())));
            meterListener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) =>
                doubleMetrics.Enqueue((instrument.Name, measurement, tags.ToArray())));
            meterListener.Start();
        }

        public ConcurrentQueue<Activity> Activities { get; } = new();

        public Activity FindActivity(string displayName, Func<Activity, bool> predicate) =>
            Assert.Single(Activities, a => a.DisplayName == displayName && predicate(a));

        public void AssertTag(string displayName, string key, object expected) =>
            Assert.Contains(Activities, a => a.DisplayName == displayName && Equals(a.GetTagItem(key), expected));

        public void AssertError(string displayName) =>
            Assert.Contains(Activities, a => a.DisplayName == displayName && a.Status == ActivityStatusCode.Error);

        public long SumLong(string metric, string? tagKey = null, object? tagValue = null) =>
            longMetrics.Where(m => m.Name == metric && Matches(m.Tags, tagKey, tagValue)).Sum(m => m.Value);

        public int CountDouble(string metric) =>
            doubleMetrics.Count(m => m.Name == metric);

        public void Dispose()
        {
            meterListener.Dispose();
            activityListener.Dispose();
        }

        private static bool Matches(KeyValuePair<string, object?>[] tags, string? key, object? value) =>
            key is null || tags.Any(tag => tag.Key == key && Equals(tag.Value, value));
    }

    private sealed class TelemetryProbeJob : Job
    {
        public string Label { get; init; } = "";
        public bool Throw { get; init; }
        public bool FailExplicitly { get; init; }
        public bool WaitForCancellation { get; init; }

        public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
        {
            if (WaitForCancellation)
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            if (Throw)
                throw new InvalidOperationException($"boom:{Label}");
            if (FailExplicitly)
                context.Fail(new InvalidOperationException($"fail:{Label}"));
        }
    }

    private sealed class DeferredTransaction : ITransactionContext
    {
        private Func<CancellationToken, Task>? pending;

        public object? Resource => null;
        public void AfterCommit(Func<CancellationToken, Task> callback) => pending = callback;
        public void AfterRollback(Func<CancellationToken, Task> callback) { }
        public Task FlushAsync(CancellationToken cancellationToken) => pending?.Invoke(cancellationToken) ?? Task.CompletedTask;
    }

    private sealed class ThrowingCacheDriver : ICacheDriver
    {
        public StoreReach Reach => StoreReach.Process;
        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) =>
            Task.FromException<CacheEntry?>(new IOException("cache unavailable"));
    }

    private sealed class FailingMailTransport : MailTransport
    {
        private protected override Task DeliverAsync(Email email, IServiceProvider? services, CancellationToken cancellationToken) =>
            Task.FromException(new IOException("smtp down"));
    }

    private sealed class SampleNotification(bool shouldSend, IReadOnlyList<string> channels) : Notification
    {
        public override IReadOnlyList<string> Via(Recipient recipient) => channels;
        public override Task<bool> ShouldSendAsync(Recipient recipient, string channel, CancellationToken cancellationToken) =>
            Task.FromResult(shouldSend);
        public override MailMessage ToMail(Recipient recipient, NotificationFormat format) =>
            new("Subject", "Body");
    }

    private sealed record TelemetryDomainEvent(bool Fail);

    private sealed class FailingFilesystemDriver : IFilesystemDriver
    {
        public Task PutAsync(string path, Stream content, Visibility visibility, CancellationToken cancellationToken) =>
            Task.FromException(new IOException("disk full"));
        public Task<Stream?> GetAsync(string path, bool publicOnly, CancellationToken cancellationToken) =>
            Task.FromException<Stream?>(new IOException("disk read error"));
        public Task<bool> ExistsAsync(string path, CancellationToken cancellationToken) =>
            Task.FromException<bool>(new IOException("disk stat error"));
        public Task<bool> DeleteAsync(string path, CancellationToken cancellationToken) =>
            Task.FromException<bool>(new IOException("disk delete error"));
    }

    [CommandSignature("telemetry:probe", "Emits console telemetry.")]
    private sealed class ProbeConsoleCommand : ICommand
    {
        public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
