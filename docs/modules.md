# Module layout

Follow Laravel's separation of application code, framework services and replaceable implementations.
Use the same folder names and namespace casing across modules.
Every C# file declares one top-level type with the same name as the file.
The namespace follows the project root and relative folder, including linked application folders.
Create a folder only when it contains code or resources.

## Framework subsystems

- Start each subsystem in `framework/<Subsystem>/`.
  Keep its public entry point, manager and service provider at that root.
  Name providers after the singular subsystem, such as `NotificationServiceProvider`.
  Split optional third-party backend drivers into standalone packages under `framework/<Subsystem>.<Driver>/` with root namespace `Larasharp.Framework.<Subsystem>` and a `<Driver><Subsystem>ServiceProvider` provider so core modules never pull heavy database, cache, cloud, or telemetry SDKs transitively.
  Keep the HTTP kernel and provider together in `Http/Bootstrap/` so routing and validation never depend on host composition.
  Use a provider when the subsystem registers services.
  Do not add empty managers or providers to value-only libraries.
  Name the provider of an optional package with `[assembly: PackageProvider<T>]`, so that applications [register it by themselves](architecture.md#installed-packages).
  The attribute is for packages that extend an application.
  Only `Tenancy.Cells.Router` has a provider for a standalone program, so it has no such attribute, and [that program registers it](cells-router.md#install).
  Otherwise an application that references the router by mistake would turn into a router.
- Put interfaces in `Contracts/`, including interfaces used by drivers, listeners, middleware and transports.
  Use the C# `I` prefix.
  Only interfaces and the plain records and enums in their signatures belong in `Contracts/`.
  This includes records reached through another record and the cases of a base record.
  Keep logic, attributes, static classes and extension methods outside that folder.
  An interface can supply a default implementation so that existing drivers continue to work when a contract grows.
  Put concrete storage, queue, cache and logging backends in `Drivers/`.
  Put concrete delivery backends in `Transports/`, notification renderers in `Channels/` and notification payloads in `Messages/`.
- Keep middleware in `Middleware/`, controllers in `Controllers/` and exception types and renderers in `Exceptions/`.
  Group other related implementations by responsibility, such as `Workers/`, `Locks/`, `Batches/` and `Failures/`.
  Keep each framework SQL file under `framework/<package>/Sql/<driver>/`, including migrations in its `migrations/` subfolder.
  Keep Lua scripts in `Lua/` and generator resources in `Stubs/`.
  Place application SQL files under `database/migrations/<driver>/` and `database/queries/<driver>/`.
- Register bindings in `Register` and perform startup checks in `BootAsync`.
  Resolve the selected implementation through its contract.
  Keep the settings of a subsystem in its own `<Subsystem>Settings` record, which implements [`ISettings<T>`](configuration.md#settings-of-a-package).
  Keep application choices in `config/`.
  Keep reusable test doubles in `framework/Testing/`.
  Framework code never references the application.

## Package directory

Prefix each local name with `Larasharp.` to get the package ID.
The last column lists direct project references and explicit NuGet references, including build tools.
Compiler analyzers referenced as projects are not runtime dependencies.

| Package | Purpose | Direct references |
| --- | --- | --- |
| Authentication | Driver-based authentication guards, user providers, token revocation, HTTP middleware, and authorization bridge | Authorization, Cache, Configuration, Events, Foundation, Http, Support |
| Authentication.Jwt | RFC 7515 and RFC 7519 JWT signing, verification, key rotation, and bearer authentication guard | Authentication, Configuration, Foundation, Hashing, Support |
| Authorization | Permission grants and resource policy authorization | Foundation |
| Bootstrap | Web and console hosts for applications | Authentication, Authorization, Broadcasting, Cache, Configuration, Console, Context, Database, Encryption, Events, Filesystem, Foundation, Hashing, Http, Logging, Mail, Notifications, OpenApi, Pagination, Process, Queue, Scheduling, Support, Validation |
| Broadcasting | Real-time event broadcasting with a built-in Pusher-protocol WebSocket server, channel authorization, and queued delivery | Configuration, Events, Foundation, Http, Queue, Support |
| Broadcasting.Encryption | Payload encryption for private-encrypted broadcast channels, in the format of Pusher clients | BouncyCastle.Cryptography, Broadcasting, Configuration, Foundation, Support |
| Broadcasting.Pusher | Pusher and Reverb broadcast drivers over the Pusher HTTP API | Broadcasting, Broadcasting.Encryption, Configuration, Foundation, Support |
| Broadcasting.Redis | Redis pub/sub broadcast driver and multi-node WebSocket backplane | Broadcasting, Configuration, Foundation, Redis |
| Cache | In-memory and null cache drivers with distributed locks | Configuration, Console, Foundation, Support |
| Cache.Database | Database cache driver | Cache, Database, Foundation |
| Cache.Redis | Redis cache driver | Cache, Foundation, Redis |
| Configuration | Environment loading, secret-masked options, and strict configuration validation | Foundation, Support, dotenv.net |
| Console | Laravel-style Artisan command parser, registry, runtime commands, and code generators | Foundation |
| Context | Execution-scoped structured context with visible and hidden state, async isolation, and serialization snapshots | Foundation, Support |
| Database | Database connections, transactions, typed queries, audit context, migrations, and seeding | Configuration, Console, Foundation, Support |
| Database.Generators | Compile-time, reflection-free SqlRow source generator for Database | Microsoft.CodeAnalysis.CSharp |
| Database.Postgres | PostgreSQL database driver and migration dialect | Configuration, Database, Foundation, Npgsql, Support |
| Database.Sqlite | SQLite database driver and migration dialect | Database, Foundation, Microsoft.Data.Sqlite, Support |
| Database.Translation | PostgreSQL SQL migration and query translator | pgsqlparser |
| Encryption | Authenticated symmetric encryption, key rotation, and payload verification | Configuration, Foundation, Support |
| Events | Inline, queued, deferred, and after-commit event dispatching | Console, Foundation, Queue |
| Filesystem | Local and in-memory storage disks with signed downloads | Configuration, Foundation, Support |
| Filesystem.Azure | Azure Blob Storage filesystem driver | Azure.Storage.Blobs, Configuration, Filesystem, Foundation |
| Foundation | Service provider lifecycle, module contracts, and driver initialization primitives | Support |
| Foundation.Generators | Source generator that lists the service providers of the installed packages at compile time | Microsoft.CodeAnalysis.CSharp |
| Hashing | Password hashing contract, hash inspection, and driver manager | Configuration, Foundation, Support |
| Hashing.Argon2 | Argon2i and Argon2id password hashing drivers | Configuration, Foundation, Hashing, Isopoh.Cryptography.Argon2, Support |
| Hashing.Bcrypt | Bcrypt password hashing driver with PHP-compatible hashes | BCrypt.Net-Next, Configuration, Foundation, Hashing, Support |
| Http | Controller-first HTTP kernel, error rendering, rate limiting, idempotency, and preflight checks | Authorization, Cache, Configuration, Context, Encryption, Foundation, Toon.Format |
| Logging | Extensible structured logging drivers (stack, single, daily, stdout, stderr, Slack, OTLP, null) and log tailing | Configuration, Console, Context, Foundation, Support |
| Mail | Log, array, SMTP, and SendGrid email transports with sending/sent events | Configuration, Events, Foundation, Queue, Support |
| Mcp | Model Context Protocol servers with typed tools, resources, and prompts over Streamable HTTP and stdio | Authentication, Authorization, Configuration, Console, Context, FluentValidation, Foundation, Http, ModelContextProtocol.AspNetCore, OpenApi, Validation |
| Notifications | Multi-channel notification dispatch, eligibility checks, and delivery transports | Configuration, Events, Foundation, Mail, Queue, Support |
| Notifications.Database | Database notification store | Configuration, Database, Foundation, Notifications |
| OAuth | OAuth 2.1 authorization server, oauth guard, and scope checks | Authentication, Authentication.Jwt, Configuration, Console, Database, Encryption, Foundation, Http, Support |
| OpenApi | OpenAPI 3.1 contract generation, validation schema transformation, bounds checking, and compatibility verification | FluentValidation, Foundation, Http, Microsoft.AspNetCore.OpenApi, Microsoft.OpenApi, Pagination, Support, Validation |
| Pagination | Cursor, offset, and simple pagination primitives, URL builders, and ASP.NET Core query binding | Http, Support |
| Process | Fluent external process execution, pipelines, concurrent pools, timeouts, and telemetry | Foundation, Support |
| Queue | Sync and null job queues with workers, retries, unique locks, chains, and batches | Configuration, Console, Context, Foundation, Support |
| Queue.Database | Database queue driver, atomic store, failed job store, and batch store | Database, Foundation, Queue |
| Queue.Redis | Redis queue driver | Configuration, Foundation, Queue, Redis, StackExchange.Redis |
| Redis | Redis connection multiplexer, scoped key-prefixed databases, and health checks | Configuration, Foundation, StackExchange.Redis |
| Scheduling | Cron and sub-minute scheduling with time zones, hooks, observers, and single-server/overlap locks | Console, Foundation, Queue |
| Support | Core primitives, clock, money, entity IDs, secrets, string and number helpers, URLs, timeboxes, lotteries, and HTTP delivery client | None |
| Telemetry | OpenTelemetry traces, metrics, and lazy OTLP log exporting | Configuration, Foundation, Logging, OpenTelemetry, OpenTelemetry.Exporter.OpenTelemetryProtocol, Support |
| Tenancy | One database per tenant, with isolated requests, jobs, cache, files, and commands | Configuration, Console, Context, Database, Foundation, Http, Queue, Scheduling, Support |
| Tenancy.Cells | Runs a Larasharp application as one of several cells that share a central database and serve different tenants | Authentication, Authentication.Jwt, Broadcasting, Configuration, Console, Database, Database.Postgres, Filesystem, Foundation, Http, Queue, Scheduling, Support, Tenancy |
| Tenancy.Cells.Control | Command line tools that create the cells of a Larasharp deployment and move tenants between them | Configuration, Console, Database, Database.Postgres, Foundation, Process, Queue, Support, Tenancy, Tenancy.Cells, pgsqlparser |
| Tenancy.Cells.Router | Sends each request of a tenant to the cell that serves it | Configuration, Database, Filesystem, Foundation, Http, Support, Tenancy, Tenancy.Cells, Yarp.ReverseProxy |
| Testing | Fluent HTTP E2E test client, response assertions, test authentication, and thread-safe fakes for cache, database, events, filesystem, HTTP, mail, notifications, processes, and queues in Larasharp | Authentication, Broadcasting, Cache, Database, Encryption, Events, Filesystem, Hashing, Http, Mail, Notifications, Process, Queue, Support |
| Testing.Runner | Pure-.NET Test Impact Analysis (TIA) and time-balanced sharding runner extension for xUnit v3 and Microsoft.Testing.Platform | Microsoft.Build.Framework, Microsoft.CodeAnalysis.CSharp, Microsoft.Data.Sqlite, Microsoft.Testing.Platform, Mono.Cecil, xunit.v3.extensibility.core |
| Validation | FluentValidation integration, `PatchField<T>` partial updates, and snake_case error mapping | FluentValidation, Foundation, Http, Pagination, Support |

## Writing a package

### Add a database cache driver

Use [the database cache provider](../framework/Cache.Database/DatabaseCacheServiceProvider.cs) as a working example.

1. Reference the cache and database contracts and Foundation.
   Implement `ICacheDriver` in `Drivers/`.
   Handle every `CacheOperation` atomically, including conditional writes, increments and owner-checked releases.
   Base expiry on the store clock.
   Set `BlocksThreads` when the underlying calls block.
2. Give the driver a unique store name.
   Read credentials in an `ISettings<T>` record, register it with `AddSettings<T>()` and validate required values when selected.
   Reuse `DatabaseOptions` for the existing database connection.
   Use `AddDriverDependency<CacheOptions, DatabaseOptions>` with the store name and `static options => options.Store`.
3. Mark the assembly with `PackageProvider<T>` and implement `IServiceProviderModule.Register`.
   Use `TryAddKeyedSingleton<ICacheDriver>` with the same name and resolve dependencies inside the factory.
   Embed and register the SQL described [below](#sql-resources).
   Implement `IHealthCheck` on the cache driver itself.
   The database probe runs `SELECT 1`, which can succeed without cache tables.
   Run the dialect's `schema` query in `CheckHealthAsync`, even after successful initialization.
   Return an unhealthy result naming the missing table or permission and the recovery command.
   Without a driver check, successful initialization alone can produce a healthy result.
   For a separate service, supply its own check as in [the Redis provider](../framework/Cache.Redis/RedisCacheServiceProvider.cs).
4. Return `StoreReach.Process` for private memory, `Machine` for a local shared file or `Everywhere` for storage shared across servers.
   Advertise an atomic store only if its locks survive cache clearing.
   Test two processes contending for one lock and two servers when claiming cross-server reach.
5. Install the package in a clean application and select it with `CACHE_STORE`.
   Exercise startup with missing credentials, an unavailable server and a healthy database.
   On PostgreSQL, prove that `SELECT 1` succeeds before publishing the cache tables.
   Assert that the cache check fails, then publish and apply migrations and verify recovery.
   Switch to `array` and verify startup without the new service.
   Test expiration, cancellation, concurrent increments, ownership and isolation with the real backend.
   Adapt the [package author example](../tests/PackageAuthor/ExamplePackage.cs) in a test project that references your driver.
   It constructs `ExampleDatabase` directly and uses SQLite storage even when you install another provider.
   Replace that constructor with your driver and pass its test credentials to `ReadSettings`.
   Change the [embedded resources](../tests/PackageAuthor/Larasharp.Tests.PackageAuthor.csproj) from SQLite files to your queries and migrations.
   Replace `sample` in their logical resource names with the driver's `Name`.
   Keep the prefixes in `Files()` aligned with those logical names.
   For a new cache implementation, also replace `new ExampleCache(new DatabaseCache(files))` with your own `ICacheDriver`.
   Changing only the database driver and the SQL resources tests the existing cache against your dialect.
   Test your provider registration and health check separately through the application host.
   Run `ExamplePackage.RunAsync` on a disposable database and verify the published migrations, tenant count, cached receipt and broadcast event.
   Run the framework's public contract checks from `Larasharp.Testing` (`DriverContracts.VerifyCacheDriverAsync`, `VerifyAtomicStoreAsync`, `VerifyQueueDriverAsync`, `VerifyNotificationStoreAsync` and `VerifyDatabaseDriverAsync`) against your drivers; each check throws `TestAssertionException` naming the failed rule and requires no test-framework package reference.
   `VerifyQueueDriverAsync` leaves its two finished batches in the batch store until normal batch pruning runs, so run it against a test database.


Use `Larasharp.Framework.Foundation.Isolation` for asynchronous scope changes.
Dispose the value returned by `IsolationFlow.Enter(scope)` in the flow that entered it, in reverse order of entry.
Use `using` to restore the previous scope even after an exception.
Background work keeps the scope it captured when it started.
Use `Larasharp.Framework.Foundation.Drivers.DriverLifecycle` for shared driver initialization and disposal.
Change settings in `WithConfig` with `settings.Change<T>` before service providers register.
See [settings of a package](configuration.md#settings-of-a-package) for hosts built by hand.

### Queued jobs

Import `Larasharp.Framework.Queue` for `QueueManager`, `JobContext`, `JobRegistry` and `PayloadJson`.
The `IPackageJobs` contract in `Larasharp.Framework.Queue.Contracts` is available through `QueueManager.Jobs` and `JobContext.Jobs`.
It exposes dispatch, registered types, scoped services and dependency creation.
Schedulers use `QueueManager.ScheduledJobs` for locks, keys and work in a fresh scope of that manager.

Register job and nested payload types with `JobRegistry.Add` before workers read them.
Use `JobRegistry.NameOf` and `JobRegistry.Serialize` for nested values and the registry's `Deserialize` to resolve only registered names.
Keep stored type names stable while jobs can still run or retry.
Drivers must round-trip the envelope with `PayloadJson.Write` and `PayloadJson.Read`.
The web JSON settings write camel-case properties and omit nulls.
Redis increments the first `"attempts"` field, so preserve its spelling and position before any nested data.

### SQL resources

Import `Larasharp.Framework.Database` for `PackageSql` and `PackageSqlFiles`.
The provider constants below live in `Larasharp.Framework.Cache`, `Larasharp.Framework.Queue` and `Larasharp.Framework.Tenancy`, respectively.
A driver or a separate package can supply SQL for another package.
Embed each query as `<prefix>.<driver>.<name>.sql` and each migration as `<prefix>.<driver>.migrations.<number>_<name>.sql`.
Register the results of `PackageSql.FindAll` as singletons before the host starts.
Use `DatabaseCacheServiceProvider.Package`, `DatabaseQueueServiceProvider.Package` or `TenancyServiceProvider.Package` as the package name.
For example, a queue dialect can register its own assembly in its provider.

```csharp
foreach (var files in PackageSql.FindAll(DatabaseQueueServiceProvider.Package, GetType().Assembly, "Example.Queue.Sql"))
    services.AddSingleton(files);
```

The last registration for each package and driver supplies both queries and migrations.
The owner is the package that executes the queries, even when a different assembly embeds them.
The winning registration supplies its own migration folder, next step and missing-table message.
Earlier registrations do not fill gaps.

A cache dialect supplies `schema`, `clear`, `adjust`, `forget`, `get`, `prune`, `release`, `replace` and `write`.
Also embed `lock_adjust`, `lock_forget`, `lock_get`, `lock_prune`, `lock_release`, `lock_replace` and `lock_write` against `cache_locks`.
PostgreSQL migrations create both tables.
The PostgreSQL `schema` query checks that each table exists and the login can select, insert, update and delete rows.
SQLite runs `schema` on the first write or an explicit `DatabaseCache.InitializeAsync` call to create missing tables and indexes.
Each result row contains one nullable text column.
A null means success, and a non-null value explains the problem.
Clearing cached entries must leave locks intact.
See [migration history queries](database.md#migration-history-queries) for a database driver's own SQL.
See [the external package test](../tests/PackageAuthor/ExamplePackage.cs) for a working driver.

## Application modules

- Application-wide providers belong in `app/Providers/`.
  Put each feature in `app/Modules/<Name>/` with a single `<Name>Module.cs` implementing `IModule`.
  This type is the feature's service provider.
  Do not register the same module through a second provider.
- Put use cases in `Actions/`, controller actions in `Http/Controllers/`, input models in `Http/Requests/` and validators in `Http/Validators/`.
  Use `Events/`, `Listeners/`, `Jobs/`, `Mail/`, `Notifications/`, `Policies/` and `Mcp/` as needed.
  Reuse the framework's contract and implementation folder conventions for module-local extensions.
- Put host commands in `app/Console/Commands/`, host composition in `bootstrap/` and route or schedule registration in `routes/`.
  Map only application controllers with explicit methods and attribute routes.
  The framework maps no endpoints or URL version prefix on its own.
  An optional package can offer endpoints that the application maps with one call, such as `app.MapOAuth()`, or middleware that the application adds, such as `pipeline.UseTenancy()`.
- Mirror feature paths under `tests/Feature/Modules/<Name>/`.
  Group unit and integration tests by subsystem under `tests/Unit/` and `tests/Integration/`.
  Keep test fixtures in `tests/Support/` and structural rules in `tests/Architecture/`.
  The rules for the boundaries between packages are in [`tests/Architecture/Boundaries/README.md`](../tests/Architecture/Boundaries/README.md).
  Update generators, tests and documentation together when changing these conventions.
