# Jobs, scheduler, events and notifications

Set `QUEUE_CONNECTION` in `.env` to `sync`, `database`, `redis` or `null`.
The default `sync` runs jobs inline without a separate worker.
For PostgreSQL or SQLite, configure the database and run `migrate` first.
For Redis, set `REDIS_CONNECTION`.
Configure PostgreSQL or SQLite alongside Redis to retain failed jobs and support batches.
With `--queue redis` and PostgreSQL or SQLite, the installer includes `Larasharp.Queue.Database` and its migrations.
Run `dotnet run --project app -- migrate` to create the failed job and batch tables.
With `--database none`, Redis queues have no database for failed jobs or batches.
Without a failed-job store the host discards failed job records.
Run a worker in a separate process for each durable connection.

```text
dotnet run --project app -- queue:work --queue=high,default --tries=3 --timeout=60
dotnet run --project app -- schedule:work
```

Use `--once` to process at most one job or `--stop-when-empty` to drain a queue.
Use `--max-jobs` or `--max-time` to bound the worker lifetime.
The timeout, backoff, sleep, rest and maximum running time use seconds.
The host creates a fresh dependency injection scope for each job.
The host scans its assembly for jobs, notifications and listeners.
Register scheduled jobs in `routes/ConsoleRoutes.cs` during application boot.

## Queue settings

Set `QUEUE_CONNECTION` or change `QueueOptions.Connection` before startup.
The database queue reads `DB_QUEUE`, `DB_QUEUE_RETRY_AFTER` and `DB_QUEUE_AFTER_COMMIT`.
The Redis queue reads `REDIS_QUEUE`, `REDIS_QUEUE_RETRY_AFTER` and `REDIS_QUEUE_AFTER_COMMIT`.
Both default to queue `default`, a reservation of 90 seconds and immediate dispatch.
Use a positive whole number of seconds and `true` or `false` for dispatch after commit.
Queue drivers ignore `queue.connections.*` repository overrides.
Change `DatabaseQueueOptions.Defaults` or `RedisQueueOptions.Defaults` through `settings.Change` before startup.

```csharp
settings.Change<DatabaseQueueOptions>((options, _) => options with
{
    Defaults = options.Defaults with { Queue = "emails", RetryAfter = 180, AfterCommit = true },
});
```

## Connections and drivers

`QueueManager` is the `Queue` service.
`QueueServiceProvider` includes every singleton `QueueConnection` registered in the service collection.
Register an `IQueueDriver` implementation under a unique connection name from your service provider.

```csharp
services.AddSingleton<AuditDriver>();
services.AddSingleton(provider => new QueueConnection("audit", provider.GetRequiredService<AuditDriver>())
{
    Queue = "invoices",
    AfterCommit = true,
});
```

The factory of a `QueueConnection` must neither connect nor use `IAtomicStore`.
Larasharp creates every connection to read `IQueueDriver.Reach` before it chooses the lock store, so the factory can run before the first job.

Select the connection with `new DispatchOptions { Connection = "audit" }` or set `QUEUE_CONNECTION=audit` as the default.
When Redis is the default queue, startup checks the configured connection.
When Redis is a secondary queue, the queue driver connects on first use.
Implement every member of `IQueueDriver` in a custom driver.
Its `Reach` says who can take its jobs, and the lock store is chosen to reach as far when one does.
`PostponeAsync` returns a reserved job to its queue after a delay without counting the attempt.

When an `IIsolationScope` is active at the dispatch, the job stores its value.
The worker passes this value to the registered `IJobIsolation`, which restores the scope or refuses the job with a `JobAdmission`.
A job with a stored scope fails when the application has no `IJobIsolation`.
The [`Larasharp.Tenancy`](tenancy.md) package registers both to run each job in its own tenant.

For a standalone queue, build a `QueueManager` from a `QueueSetup` that names connections, a default connection, a `JobRegistry`, a `TimeProvider` and an `IAtomicStore`.

| Driver | Class | Notes |
| --- | --- | --- |
| `database` | `DatabaseQueueDriver` | PostgreSQL with `FOR UPDATE SKIP LOCKED` or SQLite with `UPDATE RETURNING` |
| `redis` | `RedisQueueDriver` | Laravel's layout: a ready list, a delayed set and a reserved set per queue |
| `sync` | `SyncQueueDriver` | Runs the job at once in the caller, ignoring delay |
| `null` | `NullQueueDriver` | Discards every job |

The jobs migration creates `jobs`, `failed_jobs`, `job_batches` and `job_atomics`.
If the jobs migration is missing, run `dotnet run --project app -- migrations:publish` and then `dotnet run --project app -- migrate`.
Publishing keeps existing migrations with the same name.
If an older SQLite jobs migration lacks `job_atomics`, copy `database/migrations/sqlite/20260101000001_jobs.sql` from the current starter to a new timestamped migration such as `20270101000000_upgrade_jobs.sql`.
Keep only the missing table and its index in the new migration and only the matching drop in its rollback.
Run `dotnet run --project app -- migrate` before starting workers or using `queue:restart`.
The SQL and Lua live as embedded files under `framework/Queue.Database/Sql` and `framework/Queue.Redis/Lua`.
Queue operations use the central write connection and the database clock.
PostgreSQL keeps the tables in the `framework` schema.
SQLite keeps them in the application database, even when the default queue is synchronous.

Each `QueueConnection` sets its default queue, its `RetryAfter` and its `AfterCommit` flag.
A reservation older than `RetryAfter` becomes available to another worker, so a dead worker's job is redelivered.
Use `QueueManager.Route` or `QueueManager.Forward` to route specific job types to a connection or queue without repeating `DispatchOptions` at every call site.

## Jobs

A job derives from `Job` and implements `HandleAsync`.
The queue serializes public properties to JSON.
Use `protected internal override` in the host to customize job behavior.

- `Tries`, `MaxExceptions`, `Backoff`, `Timeout` and `FailOnTimeout` control retries and failure bounds.
- `RetryUntil(now)` sets a deadline that replaces `Tries`, as in Laravel.
- `UniqueId`, `UniqueFor` and `UniqueUntilProcessing` prevent duplicate dispatches while a job is queued or running.
  When `UniqueUntilProcessing` is set, the unique lock releases as soon as a worker starts processing the job.
  `UniqueFor` defaults to 1 hour, unlike Laravel, where a unique lock without `uniqueFor` never expires.
  This safety default frees the lock even when a crashed worker or lost job never releases it.
  Override `UniqueFor` or apply `[UniqueFor]` when a job can stay queued or run longer than 1 hour.
- `Middleware()` wraps each attempt.
- `FailedAsync` runs once after the job fails for good.

You can also declare static job defaults with attributes directly on a `Job` subclass: `[Connection]`, `[Queue]`, `[Tries]`, `[MaxExceptions]`, `[Timeout]`, `[Backoff]`, `[FailOnTimeout]` and `[UniqueFor]`.
Explicit `DispatchOptions` values override attribute defaults at dispatch time.

A job can call `context.Release(delay)` or `context.Fail(exception)` from inside `HandleAsync`.
Payloads name types only through the `JobRegistry`, so a stored payload cannot load an arbitrary type.
`JobDiscovery.Discover(assemblies)` registers every job, listener, event and notification type in those assemblies.

Laravel serializes the PHP object, including Eloquent models by ID.
Here jobs carry plain JSON data, so a job should carry IDs and load fresh rows.

## Dispatch, chains and batches

```csharp
await queue.DispatchAsync(new SendReceipt { PaymentId = id }, new DispatchOptions { Queue = "mail", Delay = TimeSpan.FromMinutes(1) }, token);
await queue.ChainAsync([new Import(), new Reindex()], new DispatchOptions(), onFailure: new NotifyImportFailed(), token);
var batchId = await queue.BatchAsync(new BatchDispatch("exports", jobs) { Then = new ExportsDone() }, new DispatchOptions(), token);
```

A chain stops at the first job that fails and dispatches its failure job before calling the failed job's hook.
A completed job releases its unique lock before dispatching the next job.
If another pending job holds the successor's lock, the chain fails and runs recovery.
The sync queue treats `context.Release(delay)` as an `InvalidOperationException` because it cannot retry later.
This stops the chain and counts as a failure in a batch.
On the `sync` connection, `context.Fail(exception)` runs the failure hooks and rethrows the exception to the caller.
A batch counts a unique job skipped as a duplicate as complete, even when dispatch waits for commit.
The original job keeps its lock.
Laravel's batch callbacks are closures; here `Then`, `Catch` and `Finally` are jobs dispatched to the batch's connection.
A failure cancels the batch unless `AllowFailures` is set.
Jobs check `context.BatchCancelledAsync` to stop early.
Call `AddToBatchAsync` to append additional jobs to an active, uncancelled, unfinished batch.
Batches need an `IBatchStore` (`DatabaseBatchStore` in production or `QueueFake` in tests).
Chains and batches require at least one job.
The queue validates every job before publishing the first.
When the database queue and batch store share a data source, the batch and its jobs commit together.
With deferred dispatch, that transaction starts after the caller commits.
Other drivers cannot roll back earlier deliveries if a later push fails.

## Transactions

`DatabaseTransaction.RunAsync(dataSource, work, token)` opens an ambient database transaction.
Inside it:

- The `database` driver joins the transaction when both use the same data source instance.
- A queue on a different data source waits for commit.
- The `redis` driver, and any connection or dispatch with `AfterCommit`, pushes after the commit.
- A rollback publishes nothing and frees any unique lock it took.

After commit, callbacks run in registration order even if an earlier callback fails.
The caller receives the exception or an `AggregateException` for multiple failures.
The database changes stay committed.

On `redis`, a crash between the commit and the push loses that one job.
That is Laravel's accepted cost, and there is no outbox.

Use `SqlSession.RunAsync` with the driver of the connection to share the transaction with application writes and their audit context.

## Workers

`queue:work` runs the worker loop.
On a failure of the worker itself, the command names the queue connection and the cause on standard error, and reports the exception.
The cause need not be the queue connection, because the worker also reads the restart signal from the atomic store:
`The worker for queue connection database failed. Redis does not answer. Check that it runs, and check REDIS_CONNECTION.`
With `--once`, `--stop-when-empty` or a positive `--max-jobs`, it exits with code 1 even if shutdown starts during a failed reservation.
An unlimited worker reports the failure and exits with code 0 when asked to stop.
Otherwise it retries until shutdown or the time limit.
A job that the worker retries or records as failed does not change the exit code.
Even after exit code 0, check the job's effects and inspect failed job storage.
Calling `Worker.RunAsync` directly retains its retry behavior.
`WorkerOptions` carries Laravel's options: connection, queues in priority order, tries, backoff, timeout, sleep, rest, max jobs, max time, stop when empty and force.

- The worker finishes the current job before it honors cancellation, maintenance mode or a restart signal.
- During maintenance mode, the worker pauses taking new jobs (sleeping at least 1 second between checks, and pausing once before exiting for `--once` or `--stop-when-empty`) and resumes after `up`, unless started with `queue:work --force` (`WorkerOptions.Force = true`).
- `QueueManager.RestartWorkersAsync` is `queue:restart`; it stores a timestamp in the atomic store.
  It reaches only the workers with the same [`APP_INSTANCE`](scaling.md#several-installations-of-one-application).
- The worker and every job timeout must stay below the connection's `RetryAfter`, or construction throws.
  Job timeouts round up to whole seconds before this check.

PHP kills a worker process when a job passes its timeout.
.NET cannot stop a running task, so the worker cancels the job's token and stops waiting.
If the job used up its tries or sets `FailOnTimeout`, it is failed at once.
Otherwise its reservation expires after `RetryAfter` and another worker retries it.
The worker then stops with `WorkerStop.TimedOut`, and `JobCommands.WorkAsync` returns exit code 1 so the supervisor restarts the process.

The worker records failures through `IFailedJobStore` before deleting the reserved job.
If recording fails, the reservation expires normally and another worker can claim the job.
When both stores share a database connection, the failure record and deletion commit together.
Implement `IQueueObserver` or enable `QueueMetrics` to observe job lifecycle transitions, durations, retries and failures.

## Middleware

- `WithoutOverlapping(key)` releases the job while another job with the same key runs.
  Call `DontRelease()` on `WithoutOverlapping` to drop overlapping attempts instead of releasing them back to the queue.
- `Skip` bypasses job execution cleanly when its condition matches.
- `RateLimited(key, maxAttempts, window)` releases the job until the window ends.
- `ThrottlesExceptions(key, maxExceptions, window)` stops running a job that keeps throwing until the window ends.
  Set `When` to throttle only matching exceptions.
  On the final attempt or on the `sync` queue, `ThrottlesExceptions` records the failure and rethrows the original exception instead of releasing.

They use the `IAtomicStore` of the application, from `Larasharp.Framework.Foundation.Contracts`.
All queue connections share one store.
An `IAtomicStore` that you register yourself takes precedence.
Every connection, including named connections, must be able to share locks across all its workers.
Startup fails if the store cannot reach them all.
The error names the connection and suggests how to configure shared storage.

Larasharp chooses the first store with sufficient reach.

1. Redis when `Larasharp.Queue.Redis` provides the default connection.
2. The central `job_atomics` table when `Larasharp.Queue.Database` supports the configured database.
3. The configured cache, except `array` and `null`.
4. Redis when `Larasharp.Redis` has a configured connection.
5. The central `cache_locks` table when `Larasharp.Cache.Database` supports the configured database.
6. Process memory.

The starter with a database uses `job_atomics` even with `QUEUE_CONNECTION=sync` and `CACHE_STORE=array`.
Run the jobs migration before scheduling tasks.
A named Redis queue requires locks across servers, so Larasharp skips SQLite in that case.
When SQLite supplies the queue and only the cache uses Redis, SQLite wins so unique locks can join job pushes.

Redis queue locks now share keys with the Redis cache lock store across all values of `APP_INSTANCE`.
Old queue locks and counters do not carry over.
Stop old workers and schedulers and drain outstanding jobs before switching versions.

The store’s `Reach` says who sees its locks: only this process, every process of this machine, or every server.
Database cache locks expire on the database clock.
With SQLite, advancing an application's test clock no longer expires an overlap lock.
The scheduler releases the lock when the task finishes.
If a process crashes, its SQLite file keeps the lock until its lifetime ends, even after a restart.
A package offers a store with `services.AddAtomicStore(new AtomicStoreCandidate(...))`.

## Scheduler

Before dispatching anything, the scheduler checks every task, including tasks that are not due.
`OnOneServer` and scheduled `WithoutOverlapping` require locks visible to at least every process on the machine.
With SQLite, `OnOneServer` logs one warning at scheduler startup because other machines cannot see those locks.
Use a store with `StoreReach.Everywhere` for schedulers on several machines.

```csharp
var schedule = new Schedule();
schedule.Job<PruneOldLogs>("maintenance").Weekdays().DailyAt("02:00").Timezone("America/New_York").WithoutOverlapping().OnOneServer();
schedule.Call("refresh-metrics", (services, token) => RefreshAsync(services, token)).EveryTenSeconds().Between("08:00", "18:00").When(() => enabled);
schedule.Command<PruneReportsCommand>("--days=30").LastDayOfMonth("23:30").Environments("Production").OnFailure(ex => Alert(ex));
```

`Scheduler.RunAsync` is `schedule:run`, `Scheduler.WorkAsync` is `schedule:work`, `Scheduler.ListAsync` is `schedule:list` (with `--next` and `--timezone`), `Scheduler.TestAsync` is `schedule:test` and returns every run of the task, `Scheduler.InterruptAsync` is `schedule:interrupt`, and `Scheduler.ClearLocksAsync` is `schedule:clear-cache`.
Due jobs are pushed onto the queue so they keep retries and failed-job tracking.
Use `Schedule.Job<T>(factory, options)`, `Schedule.Job<T>(queue, connection)`, or `Schedule.Command<TCommand>(args)` for fresh per-tick instances, queue routing, and strongly-typed command scheduling.
`Schedule.Call` and `Schedule.Command` run inline inside a fresh dependency injection scope with `WithoutOverlapping` and `OnOneServer` locks.
`Schedule.Command` resolves `IScheduledCommandRunner`, which `SchedulingServiceProvider` registers for the discovered `ICommand` types.
A failed push releases the overlap, one-server and unique locks so another scheduler or retry can recover in the same tick.
A `Before` hook that fails or is stopped also releases these locks, so the hook can run again on another server in the same minute.
Rolling back an ambient transaction releases any overlap lock acquired inside it.
Run `schedule:clear-cache` to remove stuck overlap locks after a hard worker crash.
When a task fails, the scheduler reports the exception, names the task on standard error and continues with other due tasks.
`schedule:run` and `schedule:test` exit with code 1 if any task fails.
`schedule:work` continues with the next pass.
Run `schedule:interrupt` to stop running `schedule:work` and sub-minute `schedule:run` loops gracefully.
A failure in `Before`, `OnSuccess`, `OnFailure` or `After` also makes `schedule:run` and `schedule:test` exit with code 1.
A failed hook after dispatch does not undo the dispatch.
Progress and failure lines omit command arguments.
Only `schedule:list` shows them.
Keep secrets out of scheduled command arguments and read them from settings.
Schedules default to UTC and accept IANA or system time zones via `Timezone(...)`, with composable frequencies (`EverySecond` through `EveryThirtySeconds`, `EveryTwoMinutes`..`EveryThirtyMinutes`, `HourlyAt`, `EveryOddHour`..`EverySixHours`, `At`, `TwiceDaily`, `WeeklyOn`, `MonthlyOn`, `TwiceMonthly`, `LastDayOfMonth`, `Quarterly`, `Yearly`, `Weekdays`, `Weekends`, `Sundays`..`Saturdays`, `Days`), time windows (`Between`, `UnlessBetween`), environment guards (`Environments`), and `When`/`Skip` filters evaluated before acquiring locks.
Attach `Before`, `After`/`Then`, `OnSuccess`, and `OnFailure` hooks on individual entries, or register `IScheduleObserver` to observe starting, finished, skipped, and failed lifecycle events.
`CronExpression` accepts five standard fields, `@hourly`/`@daily`/`@weekly`/`@monthly`/`@yearly`/`@annually` macros, and `JAN`-`DEC`/`SUN`-`SAT` names.
Use steps with a wildcard or a range, such as `*/15` or `5-59/15`.
Steps larger than the field maximum wrap to a single offset within the whole field.
For example, `*/61 * * * *` runs at minute 1 of every hour.

`WithoutOverlapping` skips a due run until the previous run's job finishes or fails.
With [`Larasharp.Tenancy`](tenancy.md#schedules), `PerTenant()` runs a task once for each active tenant, in the time zone of that tenant.
`OnOneServer` lets one of several racing schedulers dispatch each due minute (or due second for sub-minute schedules).
After dispatching minute tasks, `schedule:work` and `schedule:run` start removing expired locks and counters, even on minute-only schedules.
Ticks and later passes continue while cleanup runs.
A scheduler skips cleanup if its previous sweep is still running and logs failures.
PostgreSQL leaves locked rows for another pass.
Each database sweep deletes up to 5,000 rows per statement and pauses 20 milliseconds between batches.
It stops starting batches after two seconds.
SQLite limits lock waits but cannot interrupt a running delete.
Before exiting, `schedule:run` waits up to three seconds for an active sweep, including after the last sub-minute tick.
With [`APP_INSTANCE`](scaling.md#replacing-a-release), the schedulers of one installation run every task once, also without `OnOneServer`.
During maintenance mode, `schedule:run` and `schedule:work` skip scheduled tasks unless the entry calls `EvenInMaintenanceMode()`.

## Events

An event is a small past-tense record that carries IDs only.
A listener implements `IListener<TEvent>`.
`EventDispatcher` builds its table from the startup registry, and the C# `event` keyword is not used.

- A plain listener runs inside the request and is awaited.
- An event implementing `IStoppableEvent` halts propagation to subsequent listeners once `IsPropagationStopped` becomes true.
- An event or inline listener marked `[AfterCommit]` waits until the ambient `DatabaseTransaction` commits and skips on rollback.
- A listener marked `[ShouldQueue]` is stored as a `QueuedListenerJob` holding the event's type name and JSON.
  It is dispatched after the commit by default (`AfterCommit = true`) and accepts optional `Connection`, `Queue`, `DelaySeconds`, `Tries`, `MaxExceptions`, `TimeoutSeconds` and `FailOnTimeout` settings.
  Implement `IQueuedListener<TEvent>` for dynamic `ShouldQueue`, `ViaConnection`, `ViaQueue`, `Delay`, `Backoff`, `RetryUntil`, `Middleware` and `FailedAsync` hooks.
  Queued listeners must tolerate running twice.
- Implement `IEventSubscriber` (registered in DI or passed to `EventDispatcher.Subscribe`) to group handlers for multiple events, or register runtime/wildcard handlers with `Listen<TEvent>(...)` and `Listen("Order*", ...)`.
- `IEventDispatcher.DispatchIfAsync` and `DispatchUnlessAsync` conditionally dispatch events.
- `IEventDispatcher.DeferAsync` buffers matching events while work runs and dispatches them in order only when the work succeeds, while `[InlineEvent]` events always run immediately.

Laravel marks queued listeners with the `ShouldQueue` interface.
.NET analyzers reject empty marker interfaces, so this is an attribute.

Listeners and transports come from the queue's `IServiceProvider` when registered there, otherwise from a parameterless constructor.
Tests use `EventFake` with `AssertDispatched`, `AssertDispatchedOnce`, `AssertDispatchedTimes`, `AssertNotDispatched`, `AssertDispatchedCount`, `AssertNothingDispatched`, `AssertListening<TEvent, TListener>`, `FakeForAsync`, `WithoutFakingAsync`, and `Reset`.
Use `EventFake.Only`, `EventFake.Except`, `EventFake.Register`, or `EventFake.RegisterScoped` to intercept selected events while forwarding the rest to the real dispatcher.

## Notifications

A notification derives from `Notification`, picks channels in `Via`, and renders `ToMail`, `ToText` or `ToDatabase`.
`MailMessage` accepts optional `HtmlBody`, `From`, `ReplyTo`, `Cc`, `Bcc`, `Attachments` and `Headers` that flow to `IMailTransport`.
Override `DispatchFor(recipient, channel, defaults)` on a notification to customize the connection, queue, delay or `AfterCommit` setting per channel.
`INotifier` (`Notifier`) validates recipient IDs, IANA time zones, channel names and queue connections before queueing one `SendNotificationJob` per channel, supports batch sends across multiple recipients, and provides `SendNowAsync` for immediate inline delivery.
Install `Larasharp.Notifications.Database` to persist `Notification.Database` deliveries in PostgreSQL or SQLite with read tracking, or register a custom `INotificationStore` (which takes precedence).
Stored notifications use lowercase `Ulid` IDs, JSON payloads (`jsonb` on PostgreSQL), and both `recipient_type` and `recipient_id` so two recipient models sharing an ID stay isolated.
Mark a recipient class with `[RecipientType("customer")]` to keep its stored type stable when renamed, or use `Recipient.For<T>(id)` which falls back to `JobRegistry.NameOf(typeof(T))`.
Run `dotnet run --project app -- migrations:publish` and `dotnet run --project app -- migrate` to create the `notifications` table (`framework.notifications` on PostgreSQL).
Set `NOTIFICATIONS_MIGRATION_FOLDER=database/tenant/migrations` in multi-tenant applications so migrations publish to the tenant folder and startup checks do not demand the table in the central database.
Sending to `Notification.Database` without a registered `INotificationStore` fails with an error naming `INotificationStore` and `Larasharp.Notifications.Database`.
Repeated saves of the same notification ID (including retried `SendNotificationJob` runs) keep one row, preserve `read_at`, and never modify another recipient's row.
Rendering formats dates in the recipient's IANA time zone.
The mail and text channels skip a recipient without an email address or phone number, so the remaining channels and recipients still receive the notification.
The database channel still fails for an anonymous recipient without a database route.

`NotificationServiceProvider` registers `INotificationChannel` by channel name.
Register another renderer with `services.AddKeyedSingleton<INotificationChannel, PagerChannel>("pager")` and return `"pager"` from `Via`.
The worker sends the rendered `Delivery` to `INotificationTransport`.
Mail deliveries also pass through `IMailTransport`, which accepts a plain `Email` independently of notifications.
Text deliveries never reach the mail transport.

`MAIL_MAILER` selects `log`, `array`, `smtp`, `sendgrid` or a registered custom mailer.
The [mail configuration guide](mail.md) describes each transport.
Both notification transports forward email to the selected mailer.
Use `MAIL_MAILER=array` or a fake to prevent real mail delivery in tests.
Use `ArrayMailTransport.Sent` to inspect email and `ArrayTransport.SentTo<T>(recipient)` to inspect notifications.
Call `MailFake.Register(services)` after registering transports to intercept both default and named mailers.
Use [delivery checks](delivery-checks.md) to verify queued intent separately from transport delivery and enforce channel preferences at execution time.
Call `AssertSent`, `AssertNotSent`, `AssertSentVia`, `AssertSentTo`, `AssertNotSentTo`, `AssertSentTimes`, or `AssertNothingSent` on the mail fake.
To intercept notifications before mail delivery, call `NotificationFake.Register(services)` after registering transports.
To record pushed jobs, chains, and batches without executing workers or requiring PostgreSQL, call `QueueFake.Register(services)`.
`QueueFake.Register(services)` also replaces `IBatchStore` in dependency injection so services injecting `IBatchStore` directly use the fake.
Use `QueueFake.Only(types)` or `QueueFake.Except(types)` to fake selected job types while forwarding all others to the underlying driver.
Use `AssertPushedDelayed<T>()` or `AssertPushedDelayed<T>(minimumDelay)` to assert queued delays based on actual push time rather than transaction start time.
Use `AssertPushedWithChain<TFirst>(firstPredicate, chainPredicates)` with `MatchesJob<T>(filter)` to assert properties on chained jobs in order.
Run the worker or use the sync queue before calling `AssertSentTo<T>(recipient)`.

## Command handlers

Every command is a class in the package of its feature.
It reads its arguments and calls a handler, which is `JobCommands` in `Larasharp.Framework.Queue.Commands` for the queue.
Each handler writes to the given writers and returns 0 on success or 1 on failure.

| Command | Handler |
| --- | --- |
| `queue:work` | `WorkAsync` |
| `queue:restart` | `RestartAsync` |
| `queue:failed` | `FailedAsync` |
| `queue:retry <id...> \| all [--queue]` | `RetryAsync` |
| `queue:retry-batch <id>` | `RetryBatchAsync` |
| `queue:forget <id>` | `ForgetAsync` |
| `queue:flush`, `queue:prune-failed --hours` | `PruneFailedAsync` |
| `queue:clear [connection] [--queue]` | `ClearAsync` |
| `queue:prune-batches [--hours]` | `PruneBatchesAsync` |
| `queue:monitor <queues> [--max]` | `MonitorAsync` |
| `schedule:run` | `ScheduleCommands.RunAsync` |
| `schedule:list [--next] [--timezone]` | `ScheduleCommands.ListAsync` |
| `schedule:test [--name]` | `ScheduleCommands.TestAsync` |
| `schedule:interrupt` | `ScheduleCommands.InterruptAsync` |
| `schedule:clear-cache` | `ScheduleCommands.ClearCacheAsync` |
| `event:list [--event]` | `EventCommands.ListAsync` |

`queue:retry` accepts multiple failed job IDs separated by spaces or commas, and accepts `--queue` to filter failed jobs by queue name.
When the failed job store shares transactions with the target queue driver, `RetryAsync` pushes the retried job and forgets the failed record atomically in one transaction.
`queue:monitor` prints tab-separated `connection`, `queue`, `size` and `OK` or `ALERT` status rows and returns exit code 1 when any queue exceeds `--max`.

`schedule:work` calls `Scheduler.WorkAsync` directly.
No worker or scheduler loop runs inside the API process.

## Tests

Tests under `tests/Integration/Queue` run the shared driver contract against PostgreSQL, SQLite, the test dialect `acme` and Redis.
They advance a manual clock for process time and use short real delays for database time.
Set `TEST_DATABASE_URL` to a disposable PostgreSQL server and `DRIVER_REDIS` to a disposable Redis server.
Without them, the tests that need those servers are skipped.
Each test uses its own PostgreSQL database and Redis key prefix and removes them afterward.
