# Upgrade from 0.4.0

## Plan the cutover

1. Back up the database and rehearse the migration on a copy.
   Drain queued work whose serialized payloads will change.
   Stop every old web process, worker and scheduler before starting any new process.
   Allow up to 10 seconds for pending HTTP idempotency claims to be released.
   An earlier host shutdown deadline ends that wait.
   Keep them stopped while applying migrations.
2. Plan for Redis lock keys to change and counters to restart.
   Redis idempotency records cannot replay responses saved under the old keys.
   Reconcile outstanding requests before allowing clients to retry them.
   PostgreSQL claims remain usable.
3. Require a fresh sign-in for tenant JWTs.
   With Cells, everyone must sign in again.
   Coordinate external token issuers and encrypted broadcast consumers with the release.
4. Deploy the same packages and settings to every host.
   Check startup, migrations, authentication and queue processing before reopening traffic.
   To roll back, stop all new processes before restoring compatible data and restarting old binaries.

## Queue workers and tests

Empty all Redis queues before setting `APP_INSTANCE` for the first time.
For example, setting it to `cell-a` changes `app:prod:queues:{default}` to `app:prod@cell-a:queues:{default}`.
Waiting jobs stay under the old prefix.

With an unchanged prefix, Redis workers accept existing ready, delayed and reserved jobs with compatible payloads.
They keep the stored attempt count and prefix each reservation with a counter outside the JSON.
Expired reservations count toward the next attempt.
Stop old workers before starting new ones because old workers cannot read prefixed entries.
Drain those entries with new workers before rolling back, or restore the backup.

Register queue services before calling `QueueFake.Register(services)`.
The fake wraps installed connections and rejects unknown names.
Pass an inner driver to `new QueueFake(registry, driver)` when using `Only` or `Except` outside dependency injection.
Forwarding without a driver now throws `InvalidOperationException`.

## Packages

In `Directory.Packages.props`, replace the old `PackageVersion` entries and pin every Larasharp package, including `Larasharp.Testing`, to the same target release.
In `app/MyApp.App.csproj`, replace the corresponding `PackageReference` entries and add a reference for each selected driver.
Keep the existing linked files under `bootstrap`, `config`, `routes` and `database/seeders`.
Keep `Larasharp.Testing` in the test project.
Keep the `Larasharp.Framework` namespace prefix in C#.

| Previous reference | Replacement |
| --- | --- |
| `Larasharp.Framework` | `Larasharp.Bootstrap` |
| `Larasharp.Database` alone for PostgreSQL | Add `Larasharp.Database.Postgres` |
| `Larasharp.Cache.Postgres` | `Larasharp.Cache.Database` and the selected database driver |
| `Larasharp.Queue.Postgres` | `Larasharp.Queue.Database` and the selected database driver |
| `Larasharp.Hashing` alone | Add `Larasharp.Hashing.Bcrypt` or `Larasharp.Hashing.Argon2` for the algorithms you use |
| `Larasharp.Broadcasting` alone for hosted or encrypted channels | Install `Larasharp.Broadcasting.Pusher` for Pusher or Reverb and ensure `Larasharp.Broadcasting.Encryption` is available for encrypted channels |

Install `Larasharp.Telemetry` for `OTEL_ENABLED=true`, `LOG_CHANNEL=otel` or `LOG_CHANNEL=opentelemetry`.
The standard starter references `Larasharp.Authentication.Jwt` and `Larasharp.Hashing.Bcrypt` explicitly.
For SQLite add `Larasharp.Database.Sqlite`.
For Redis add `Larasharp.Cache.Redis`, `Larasharp.Queue.Redis` or `Larasharp.Broadcasting.Redis` for each role in use.
When using a Redis queue with a database for batches and failed jobs, also add `Larasharp.Queue.Database`.
Use `Larasharp.Filesystem.Azure` for Azure storage and `Larasharp.Notifications.Database` for persisted notifications.
After changing references, run `dotnet restore` at the solution root and review any lockfile changes.
The installer includes only selected drivers.
Install the package before switching drivers.
With `--database none`, the installer omits migrations and refuses database cache and queue choices.
The 0.4.0 starter built `MyApp.App.dll` from `MyApp.App.csproj`.
To adopt the new starter's output name, add `<AssemblyName>MyApp.Host</AssemblyName>` to the app project's property group.
Update service definitions and container entry points to `dotnet MyApp.Host.dll` in the same deployment.
A package update alone does not rename your assembly.

## Startup and configuration files

Keep the generated package list separate from application providers.
Replace `ApplicationOptions.Load`, `ApplicationOptionsBuilder` and `ApplicationOptions` injection with a single `SettingsStore` and typed records.
Convert configuration files that override package settings to accept `SettingsStore` and call them from `WithConfig`.
Move custom `ServicesConfig` assignments to explicit sections and remove the old callback once its entries are migrated.
Move HTTP overrides from `AppConfig.ConfigureHttp` to `HttpConfig`.

### Wire the host

Replace `Larasharp.App` in the examples with your application namespace.
Keep the entry point in `app/Program.cs` for both versions.

```csharp
using Larasharp.App.Bootstrap;

return await Application.Configure().RunConsoleAsync(args).ConfigureAwait(false);
```

In `bootstrap/Application.cs`, keep your existing `Configure()`, providers, routes, middleware, OpenAPI and exception handlers.
Replace the beginning of `Build()` shown here, keeping the remaining calls in the chain.
The 0.4.0 builder passed an `ApplicationOptionsBuilder` and an `Env` to the callback.

```csharp
// 0.4.0
ApplicationDefinition.Create(typeof(Application).Assembly)
    .WithProviders(Providers.All)
    .WithConfig((config, env) => AppConfig.Configure(config, env))
    .WithHttp(AppConfig.ConfigureHttp)
```

Create `bootstrap/Packages.cs` alongside `Application.cs`.
Use your application's namespace in both files.
The Foundation generator supplies `All` from the installed packages.

```csharp
using Larasharp.Framework.Foundation;

namespace Larasharp.App.Bootstrap;

[PackageList]
internal static partial class Packages;
```

Omit `WithConfig` when you keep all package defaults.
If you only customize named rate limits, register `HttpConfig.Configure` with `WithHttp`.

```csharp
ApplicationDefinition.Create(typeof(Application).Assembly)
    .WithPackages(Packages.All)
    .WithProviders(Providers.All)
    .WithHttp(HttpConfig.Configure);
```

In `config/HttpConfig.cs`, import `Larasharp.Framework.Http` and `Larasharp.Framework.Configuration`.

```csharp
internal static class HttpConfig
{
    internal static void Configure(HttpOptions http, SettingsStore settings)
    {
        http.RateLimits["sign-in"] = 5;
    }
}
```

When you also override package settings, the new `WithConfig` callback receives only the store.
Register packages before your own providers so your registrations can override the defaults.

```csharp
ApplicationDefinition.Create(typeof(Application).Assembly)
    .WithPackages(Packages.All)
    .WithProviders(Providers.All)
    .WithConfig(settings =>
    {
        AppConfig.Configure(settings);
    })
```

Compare each starter configuration file with the settings record of its package.
When the package already reads the same environment variables with the defaults you need, remove the old callback and its file.
Convert each remaining callback in the same block and retain the order of dependent overrides.
Keep application-specific overrides in `settings.Change<T>` and custom dotted keys in `settings.Section`.
Check existing consumers of dotted keys before removing a section.
Keep `OpenApiConfig` and any other configuration that the host uses directly.
For a custom `WithHttp((http, settings) => ...)` callback, the second parameter is now `SettingsStore`.
Read records with `settings.Get<T>()` there, after all configuration changes.
Both `ApplicationServices.Config` and `ApplicationDefinition.LoadConfiguration(root)` return that store.
Replace direct property access such as `host.Config.App` with `host.Config.Get<AppOptions>()`.

### Convert a configuration file

Here is a complete 0.4.0 `config/AppConfig.cs` for an application that customizes locale and request limits.

```csharp
// 0.4.0
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Http;

namespace Larasharp.App.Config;

internal static class AppConfig
{
    internal static void Configure(ApplicationOptionsBuilder config, Env env)
    {
        config.App = config.App with { Locale = env.String("APP_LOCALE", "en") };
        config.RateLimits = new RateLimitOptions(env.Int("RATE_LIMIT_PER_MINUTE", 90));
    }

    internal static void ConfigureHttp(HttpOptions http, ApplicationOptions settings)
    {
        http.RateLimits[HttpOptions.DefaultLimiter] = settings.RateLimits.PerMinute;
    }
}
```

Replace it with this file.
`Change` receives the package defaults and the environment reader.
A `with` expression preserves properties you do not override.

```csharp
using Larasharp.Framework.Configuration;

namespace Larasharp.App.Config;

internal static class AppConfig
{
    internal static void Configure(SettingsStore settings) =>
        settings.Change<AppOptions>((app, env) => app with
        {
            Locale = env.String("APP_LOCALE", "en"),
        });
}
```

Put the limit in `config/HttpConfig.cs`.
The HTTP provider reads this record, so remove the old limiter assignment.

```csharp
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Http;

namespace Larasharp.App.Config;

internal static class HttpConfig
{
    internal static void Configure(SettingsStore settings) =>
        settings.Change<RateLimitOptions>((limits, env) => limits with
        {
            PerMinute = env.Int("RATE_LIMIT_PER_MINUTE", 90),
        });
}
```

### Keep existing SQLite tenant files

For example, replace a SQLite tenancy directory override on `TenancyOptions` with this call inside database configuration.
Add the SQLite package and import `Larasharp.Framework.Database`.

```csharp
settings.Change<SqliteSettings>((sqlite, env) => sqlite with
{
    DatabaseDirectory = env.String("DB_SQLITE_DIR", "database/tenants"),
});
```

Rename `TENANCY_SQLITE_DIR` to `DB_SQLITE_DIR` and preserve the existing path.
Only the SQLite driver checks for the old setting now.
The SQLite package already reads this key when you use its built-in defaults.

In hand-built hosts, register one store instance and finish all changes before the first settings read.
Use `AddSettings<T>()` for package records.
Do not register competing stores or supply settings through arbitrary factories.
Use `settings.Change<T>` instead of callbacks on OAuth and tenancy providers.
Database, Redis, OAuth and tenancy providers support parameterless construction.
Call `settings.CreateEnv()` when you need an `Env` outside a change callback.
See [configuration](configuration.md) for the registration sequence.

## Settings

The configuration repository keeps environment keys and custom sections.
It does not synthesize package aliases.
For example, `APP_NAME=Demo` provides a typed name but does not create `app.name`.

```csharp
// 0.4.0
var name = config.String("app.name");
```

Inject `AppOptions` directly when possible or read the record from the store.

```csharp
var name = settings.Get<AppOptions>().Name;
```

For your own dotted keys, migrate the code that supplies them.
This 0.4.0 example ran inside `WithConfig`.

```csharp
// 0.4.0
config.Set("reports.format", env.String("REPORT_FORMAT", "csv"));
```

Register the section before provider registration.
Existing consumers can still call `config.String("reports.format")` on `IConfigRepository`.
Use `Change<T>` for package settings because custom sections do not override typed records.

```csharp
settings.Section("reports", new ConfigMap
{
    ["format"] = settings.CreateEnv().String("REPORT_FORMAT", "csv"),
});
```

Replace dotted repository lookups and builder setters with injected records from the owning package.

| Old keys or members | Read or change |
| --- | --- |
| `app.name`, `app.env`, `app.debug` | `AppOptions.Name`, `Environment`, `Debug` |
| `app.timezone`, `app.locale`, `app.fallback_locale`, `app.url` | `AppOptions.Timezone`, `Locale`, `FallbackLocale`, `Url` |
| `app.key`, `app.cipher` | `EncryptionOptions.Key` and `Cipher` in `Larasharp.Framework.Encryption` |
| `auth.guard`, `auth.defaults.guard`, `AuthOptions.Default` | `IAuthManager.DefaultGuard` for the effective guard, `AuthOptions.Guard` for configuration |
| `database.*`, `DatabaseConfigured` | `DatabaseOptions`, `PostgresSettings`, `SqliteSettings` and the selected driver's configuration check |
| `cache.*`, `queue.*`, `RedisConnection` | `CacheOptions`, `QueueOptions`, `RedisOptions` |
| `queue.connections.*` | `DatabaseQueueOptions.Defaults` or `RedisQueueOptions.Defaults` using `QueueDefaults` |
| `mail.*`, `MailOptions` | `MailSettings` and `SmtpOptions` in Mail |
| `filesystem.*`, `filesystems.*`, `services.azure.storage_container` | `StorageOptions` and `AzureStorageOptions` |
| `logging.*`, `telemetry.enabled` | `LogOptions`, `TelemetryOptions` |
| `broadcasting.*` | `BroadcastOptions`, `PusherBroadcastSettings`, `RedisBroadcastOptions` |
| `cookies.*`, `rate_limits.per_minute` | `Http.Cookies.CookieDefaultsOptions` and `Http.RateLimitOptions` |
| `hashing.*` | `HashingOptions`, `BcryptOptions`, `ArgonOptions` |
| `services.slack.webhook_url` | `LogOptions.SlackWebhook` |
| `services.sendgrid.api_key` | `MailSettings.SendGridApiKey` |
| `NotificationTransport` | `NotificationSettings.Transport` |

Use `EffectiveSecure(environment)` when reading the resolved cookie policy.
Handle nullable `Secure` and `PerMinute` overrides.
Pass `StorageOptions` to `FilesystemManager` and `SignedDownload.DownloadAsync`, and `MailSettings` to `MailManager`.
Use `config:show filesystem` to inspect the disk.
The command masks credentials and unknown drivers and shows environment inputs before code overrides.
Supply `APP_NAME` and `APP_ENV`, valid absolute URLs and valid driver settings before startup.
Check mail settings even in non-HTTP processes.
An unused Redis driver or Azure connection does not by itself require credentials or a container.

Set `NOTIFICATION_TRANSPORT=array` explicitly in tests.
The default is `log` even with `MAIL_MAILER=array`.
`NotificationTransports.Create` was removed; resolve `INotificationTransport` from DI or construct `LogTransport` and `ArrayTransport` directly.
Register an `INotificationStore` before using the database channel.
It throws when the store is missing.
`StoredNotification`, `Delivery.Id`, `SendNotificationJob.NotificationId`, and `INotificationStore` now use lowercase `Ulid` identifiers, require `recipient_type` alongside `recipient_id`, and store JSON payloads (`jsonb` on PostgreSQL).
Finish all waiting notification jobs that carry legacy `Guid` IDs before upgrading.
Mark recipient classes with `[RecipientType("...")]` for a stable name across renames, or use `Recipient.For<T>(id)` and `Recipient.TypeOf<T>()` (falling back to `JobRegistry.NameOf(type)`, with `Recipient.DefaultType` as the default).
Existing notifications stored for a recipient without a type stay under `Recipient.DefaultType` if the application later declares a recipient type; migrate or query both types if you need historical rows.
Preserve `Delivery.Id` and `SendNotificationJob.NotificationId` across retries.
The memory store ignores repeated IDs and orders notifications by time and ID.

Register custom trace and meter names through `AddTelemetrySource` or `TelemetrySettings`.
The wildcard for all Larasharp sources is gone.
When constructing `TelemetryProvider` directly, pass the optional `sources` argument to subscribe to package sources.
Jobs without a parent and scheduled tasks start independent traces.

## Database and migrations

Register `IDatabaseManager` even when supplying your own `NpgsqlDataSource`.
The data source alone does not enable queue and cache backends.
Use `PostgresConnectionOptions` or `SqliteConnectionOptions` instead of constructing the abstract `DatabaseConnectionOptions`.
Use `CentralConnection()` for central work and `CreateConnection(options)` for another database.
### Open a PostgreSQL connection

In 0.4.0 a standalone caller built generic options from the application and asked the manager for its default connection.
Here `services` contains the database provider and driver registrations.

```csharp
// 0.4.0
var options = DatabaseConnectionOptions.FromOptions(application.Database);
await using var manager = new DatabaseManager(services, options);
var result = await manager.Connection().ScalarAsync<int>(SqlQuery.Raw("SELECT 1"));
```

With the PostgreSQL package, use `PostgresSettings` for connection details.
The central connection always targets the configured application database.
Use `Connection()` instead for work that follows the current tenant.

```csharp
var options = settings.Get<PostgresSettings>().ToConnectionOptions();
await using var manager = new DatabaseManager(services, options);
var result = await manager.CentralConnection().ScalarAsync<int>(SqlQuery.Raw("SELECT 1"));
```

When the host owns the manager, inject `IDatabaseManager` and leave disposal to the host.
Dispose connections you create with `manager.CreateConnection(options)` yourself.
For raw strings, replace `DatabaseConnectionOptions.FromConnectionString(name, "pgsql", value)` with `PostgresConnectionOptions.FromConnectionString(name, value)`.
Use `SqliteConnectionOptions.FromConnectionString(name, value)` for SQLite.
Replace `DatabaseServiceProvider.ConnectionString(application)` with `options.BuildConnectionString(false)` for the PostgreSQL write connection.
Keep that string out of logs.

When central PostgreSQL is configured, its provider replaces an earlier default `NpgsqlDataSource` registration.
If callers need another default, replace the registration after the PostgreSQL provider runs.
Prefer a keyed registration for an unrelated data source so other consumers still receive the central one.

### Prepare SQL and migrations

Remove `IncludeDown` from `MigrationOptions` construction and deconstruction.
The flag had no effect.

Pass the driver after the data source in `SqlSession.RunAsync`.
Replace migration command overloads taking a connection string with driver-backed connections.

Move application queries to `database/queries/<driver>/` and migrations to `database/migrations/<driver>/`.
For PostgreSQL, use `database/queries/pgsql/` and `database/migrations/pgsql/`.
For SQLite, use `database/queries/sqlite/` and `database/migrations/sqlite/`.
Keep the file names of existing migrations so that the runner recognizes the ones already applied.
Change `SqlFileCatalog.Read(directory, name)` to `SqlFileCatalog.Read(directory, driver, name)`.
Application queries cannot override framework migration SQL.
Supply any application-specific audit SQL yourself.
Add a trigger that calls `history.capture()` to every audited PostgreSQL table, including tables created outside migrations.
In background jobs, wrap audited writes in `WithContextAsync` with a `DatabaseSessionContext` containing the actor and request ID.
`migrations:publish` writes files only for the selected `DB_CONNECTION`.
Run it once for each database your application supports and review the files before applying them.
The [SQLite translator](sql-translation.md) recognizes unchanged installer and published package migrations that need no SQLite output.
Review edited migrations and your own SQL separately.

```sh
dotnet run --project app -- migrations:publish
dotnet run --project app -- migrate
```

Include the jobs migration for SQLite even with the sync queue.
Do not depend on PostgreSQL cache traffic to create tables.
SQLite cache reads, health checks and pruning no longer create storage.
Allow the first writer to create the cache file and tables.
Check `DB_PORT` and `DB_SSLMODE` before deploying.
SQLite applies `DB_BUSY_TIMEOUT` from the first statement.
Review stored GUID casing and date and time text against [SQLite bindings](database.md).
Bind integral values for translated SQLite `LIMIT` and `OFFSET`.

Remove explicit transaction control from transactional PostgreSQL migrations.
Use the supplied connection in seeders and supply a nonempty seed file when requested.
Do not expect `migrate:fresh` to wipe a database without migrations.
Handle connection failures during commit and make rollback callbacks safe after a lost connection.
Assign existing open tenants before creating a first cell if they would otherwise lack a cell.

## Cache and queue

If you construct `CacheManager` directly, change `new CacheManager(services, application, clock)` to `new CacheManager(services, clock)`.
Pass the optional `IIsolationScope` as the third argument for scoped keys.
Register the settings store, application and cache settings, and keyed cache drivers in `services`.
The manager reads those settings when resolving a store, even when you supply its name.

Use canonical integer strings for counters and lifetimes no longer than 36,500 days.
Replace `RedisThrottle` and direct `RedisAtomicStore` construction with the configured stores.
Use a lock store visible to every process that can reserve a job.
A shared queue with insufficient lock reach fails startup.
Process-only locks cannot protect `--isolated`, `WithoutOverlapping` or `OnOneServer`.
After a crash, SQLite schedule locks can remain until expiry.

Allow workers and schedulers to pause during maintenance.
Await `IsActiveAsync`, `CurrentAsync`, `ActivateAsync` and `DeactivateAsync` on `IMaintenanceMode`.
Allow time for outstanding reservations, pushes and unique locks to finish during shutdown.
A stop during a before hook prevents execution.
A failed inline before hook releases its single-server claim.
Read the result list from `Scheduler.TestAsync`.

## HTTP and authentication

Update clients to read typed IDs as plain JSON values.
Replace `LegacyId<T>` with `IntId<T>` and regenerate OpenAPI clients for `IntIdOfX` components.
Expect lowercase `Str.Ulid()` output.
Rename controller members that hide `Cookies`, `Cookie`, `HasCookie`, `QueueCookie` or `ForgetCookie`.
Use the pipeline extensions instead of constructing internal cookie and authentication middleware.
Handle HTTP 503 when rate limiting, idempotency or token revocation cannot reach the cache.

Replace `JwtOptionsLoader` with the settings store.
Configure signing material for `AUTH_GUARD=jwt` and remove `JWT_PUBLIC_KEY` for HS256.
Supply valid OAuth keys and an HTTPS issuer when `APP_URL` uses plain HTTP.
Workers and commands also validate these settings.
`TestApplication` does not discover your application's packages.
Reference the packages you use in tests and register their providers explicitly.
For JWT and Argon2, import `Larasharp.Framework.Authentication`, `Larasharp.Framework.Hashing` and `Larasharp.Framework.Testing`.

```csharp
var builder = TestApplication.Create()
    .WithEnv("HASH_DRIVER", "argon2id")
    .ConfigureServices(services =>
    {
        new JwtAuthenticationServiceProvider().Register(services);
        new Argon2HashingServiceProvider().Register(services);
    });
```

Set `QUEUE_CONNECTION=sync` when a test expects a job to finish during the request.
Test hosts that boot your real application share rate limit counters for the same caller when they share a cache store, application name and environment.
Give those hosts separate cache stores, or use `TestApplication`, which keeps the counters in its own memory.

Declare custom guard names with `services.AddDriverName<IAuthGuard>("name")`.

Check central URLs and OAuth issuers separately from tenant hostnames.
Accept tenant headers only on listed or owned hosts.
External Cells issuers must set `JwtTokenService.RevocationPlace` to `"database"` and include tenant scope as described in [Cells](cells.md#revoked-tokens).

Replace `options.Bcrypt` and `options.Argon` on `HashingOptions` with injected `BcryptOptions` and `ArgonOptions`.
A driver's nullable `Verify` inherits `HashingOptions.Verify` when unset.
In direct callers use `bcrypt.Verify ?? hashing.Verify` or `argon.Verify ?? hashing.Verify` so an omitted override does not disable verification.

Resolve hashers through `IHashManager.Driver(name)` or keyed `IHasher`.
Pass a default driver name and drivers or use dependency injection to construct `HashManager`.
Match driver name casing and set `HASH_DRIVER` if no package supplies a default.
Check existing Argon2 hashes against [resource limits](hashing.md).
Each driver's `Info` and `IsHashed` recognize only that driver's hashes.

## Broadcasting

Replace `BroadcastSigning.BuildRestQueryString` with `PusherSigning.BuildRestQueryString` from `Larasharp.Broadcasting.Pusher`.
Channel authorization stays in `BroadcastSigning`.

Set `BROADCAST_WEBSOCKET_KEY` and `BROADCAST_WEBSOCKET_SECRET` outside local and testing environments when selecting or mapping WebSockets.
Pusher and Reverb credentials do not supply these settings.
Pusher and Reverb reject broadcasts inside a tenant because they cannot isolate the channels.
Set `BROADCAST_CONNECTION=websocket` for tenant broadcasts and configure a shared backplane when running multiple servers.
Fix conflicting socket credentials (4001) and unsupported protocol versions (4007).
Remove reserved `larasharp:` event names and malformed protected channel prefixes.

Move encrypted clients from AES-GCM to Pusher-compatible NaCl secretbox.
Use `BroadcastEncrypter` instead of payload helpers on `BroadcastSigning`.
Remove `PusherBroadcastOptions.Encrypted`.
Forward encrypted Redis payloads unchanged and never send raw payloads to encrypted hub channels.
Keep the encryption master key on Pusher and WebSocket drivers for channel authorization.
Delivery also requires an `IBroadcastEncrypter` on the manager.
For a standalone manager, use `new BroadcastManager(driver, encrypter: new BroadcastEncrypter(masterKey))`.
For a container-backed manager, install `Larasharp.Broadcasting.Encryption` and set `BROADCAST_ENCRYPTION_MASTER_KEY` to a base64-encoded 32-byte key.
Without an encrypter, preparing a message for an encrypted channel throws.
Read `BroadcastRecord.PlainPayload` in tests.

## Commands and exit codes

Use `about` to detect invalid settings and unregistered drivers.
Handle an unknown maintenance state when the store cannot be read.
If you override `IMaintenanceMode`, `about`, `down` and `up` now use your registration even with `MAINTENANCE_DRIVER=file`.
Make the implementation available during registration.
Only cache-backed `down` and `up` start the host.
If registration fails, these commands use the available registrations without starting the host and warn after a successful change.
Update scripts that parse `about` errors to expect the maintenance driver name instead of the cache store name.
Keep `storage/framework/down` as a file when present.
Both file maintenance readers reject a directory at that path.
Inaccessible maintenance storage now gives `maintenance: unknown` and prevents `up` from reporting success.
Use `config:show` for masked diagnostics even when application settings are invalid.

Treat unexpected command failures as exit code 1.
Read the log for details instead of parsing console error text.
In 0.4.0, unhandled exceptions went to the .NET logger, which prints on the console by default.
They now go to the active [log channel](logging.md#exception-reports) as the event `exception.reported`, once for each failure of a request, command, worker or scheduled task.
The console shows only a short message without the exception, unless you select `stdout` or `stderr` as the channel.
Point alerts and searches that read console output at the log channel.

These commands now exit with code 1 where 0.4.0 exited with 0 or kept retrying, so check cron entries, service managers and deployment scripts:

| Command | Exits with 1 when |
| --- | --- |
| `schedule:run`, `schedule:test` | A task or one of its hooks fails. Other due tasks still run. |
| `queue:work` with `--once`, `--stop-when-empty` or a positive `--max-jobs` | The queue connection fails. |

`schedule:work` and an unlimited `queue:work` keep running after a failure and exit with 0 when asked to stop.
A job that is retried or recorded as failed does not change the exit code.

Whoever catches an exception now reports it.
If your code catches a failure of a nested command or a synchronous job and does not rethrow it, call `IApplicationExceptionHandler.ReportAsync` there.
Otherwise the request, command or worker around it reports the failure.

### Invoke commands from application code

A 0.4.0 caller could rely on `ConsoleCommandRunner.RunAsync` to throw on a failed command.

```csharp
// 0.4.0
await runner.RunAsync(command, arguments, services, token);
```

Use `CallAsync` to capture both streams.
Check the exit code yourself before continuing, even if the call did not throw.

```csharp
var result = await runner.CallAsync(command, arguments, services, cancellationToken: token);
if (!result.Succeeded)
    throw new InvalidOperationException($"Command exited with {result.ExitCode}: {result.Error}");
await output.WriteAsync(result.Output);
```

To stream output, return the code from `await runner.ExecuteAsync(command, arguments, services, output, error, cancellationToken: token)`.
Use `Larasharp.Framework.Queue.Commands.JobCommands` and `Larasharp.Framework.Scheduling.Commands.ScheduleCommands` for the public helpers.
Keep `schedule.Command<TCommand>()` calls and remove static references to `ScheduleCommandExtensions`.
The method now belongs to `Schedule`.

### Update imports

Prefix both namespace columns with `Larasharp.Framework.`.
Change explicit type names as well as `using` directives.
Keep the old import when you still use other types from it.

| Types | 0.4.0 namespace | New namespace |
| --- | --- | --- |
| `AuthOptions` | `Configuration` | `Authentication` |
| `BroadcastOptions`, `PusherBroadcastOptions`, `RedisBroadcastOptions`, `WebSocketBroadcastOptions` | `Configuration` | `Broadcasting` |
| `CacheOptions` | `Configuration` | `Cache` |
| `DatabaseOptions` | `Configuration` | `Database` |
| `EncryptionOptions` | `Configuration` | `Encryption` |
| `StorageOptions` | `Configuration` | `Filesystem` |
| `HashingOptions`, `BcryptOptions`, `ArgonOptions` | `Configuration` | `Hashing` |
| `RateLimitOptions` | `Configuration` | `Http` |
| `LogOptions` | `Configuration` | `Logging` |
| `SmtpOptions` | `Configuration` | `Mail` |
| `QueueOptions` | `Configuration` | `Queue` |
| `TelemetryOptions` | `Configuration` | `Telemetry` |
| `DatabaseSessionContext`, `MigrationOptions`, `SqlColumnAttribute`, `SqlRowAttribute`, `TransactionOptions` | `Database.Contracts` | `Database` |
| `MailManagerExtensions` | `Mail.Contracts` | `Mail` |
| `NotifierExtensions` | `Notifications.Contracts` | `Notifications` |
| `RedisConnectionOptions` | `Redis.Contracts` | `Redis` |
| `AtomicCount`, `IAtomicStore` | `Queue.Contracts` | `Foundation.Contracts` |
| `MemoryAtomicStore` | `Queue.Locks` | `Foundation` |
| `JobCommands` | `Console.Commands` | `Queue.Commands` |
| `ScheduleCommands` | `Console.Commands` | `Scheduling.Commands` |

For new features, import `Http` for `HttpCookie` and `Http.Cookies` for `CookieDefaultsOptions`.
The SQL translation package places `ParsedSqlFile`, `ParsedSqlStatement`, `SkippedSqlFile`, `SqlFileAction`, `SqlFileActionKind`, `SqlFileKind`, `SqlTargetOutput`, `SqlTranslationDiagnostic` and `SqlTranslationReport` in `Database`.
Import `Database.Contracts` for `ISqlTranslationTarget`.
The newly public `DriverHealthCheck<T>` and `DriverLifecycle` live in `Foundation.Drivers`.

### Verify the application

Build the application and run its tests before deploying.
Check `about` with production settings in a staging environment.
Exercise a read and a write through each selected store and confirm that workers can reserve and complete a test job.
Verify the job's expected effects and inspect failed job storage.
A worker can exit with code 0 after retrying a job or recording a failure.
Check tenant isolation and sign in with a freshly issued token before restoring traffic.

## Package authors and custom drivers

Applications using only built-in providers can stop here after updating their imports.
The following sections cover custom providers, command handlers and storage implementations.

### Command providers

Resolve package commands through the registry instead of referencing handler types.
Replace `ConsoleServiceProvider.CommandTypes` with `CommandEntries`.
Return `IReadOnlyList<CommandEntry>` from `ICommandProvider.Commands`.
Replace `UseEvents` with `UseObserver` and register an `IFailureDescriber` for safe errors.
Do not cast `ConsoleCommandRunner` to `IScheduledCommandRunner`.
Database commands build a container but skip boot, as do installation commands such as `oauth:install` and `tenant:install`.
Commands with `Boots = false` do not emit starting or finished events.

### Driver contracts

Rebuild against the new packages and follow the [driver guide](modules.md#add-a-database-cache-driver).
Implement `IIsolationScope.Capture()` for background work.

- Custom `IDatabaseManager` implementations must expose `DatabaseConnectionOptions CentralOptions` and `IDatabaseConnection CentralConnection()` for the application database, independent of tenant selection.
  Implement `DatabaseConnection CreateConnection(DatabaseConnectionOptions options, string? directory = null)` for caller-owned connections.
  Preserve the manager's listeners and destructive-command guard on new connections.
- Implement `IDatabaseDriver.ReadSettings`, `FailedStatementAbortsTransaction`, `ReachOf` and `ExistsAsync`.
  Use `IsConfigured` and `ReadCentralSettings` for central settings.
  Accept connection options in `DescribeFailure` and provide safe diagnostics through `DescribeConnectionFailure`.
  Supply `DefaultSchema` for schema diagnostics.
  Review migration dialect hooks, parameter binding and [embedded SQL](modules.md#sql-resources).
- Return `CacheEntry` with remaining duration from `ICacheDriver.ExecuteAsync`.
  Accept cancellation, use `CacheVerb`, pass lifetimes and remove the timestamp from `PruneAsync`.
  Report `BlocksThreads` on blocking cache and database drivers.
  Implement `IThrottleStore.DecrementAsync` for refunded requests.
- Move `IAtomicStore` and `AtomicCount` imports to `Larasharp.Framework.Foundation.Contracts`.
  Implement `Reach` and `PruneAsync`.
  Use `MemoryAtomicStore` from Foundation for local work.
- Implement `IQueueBackend.FindConnection` and report `IQueueDriver.Reach`.
  Keep factories free of connections and atomic store resolution.
  Move default connection checks to `IQueueDriver.ValidateDefault()` so fully faked tests need no server.
  Set `IQueueDriver.NeedsFailedJobStore` to `false` for inline or discard drivers.
  Other drivers default to `true`, so startup warns when the default driver lacks failed-job storage.
  Accept `TimeSpan` delays on push and release.
  Implement `PostponeAsync` to restore the attempt count.
  Bound pop and push operations internally because shutdown can pass `CancellationToken.None`.
  Replace `PostgresCache` with `DatabaseCache(PackageSqlFiles)`.
  Construct database queue, failed job, atomic and batch backends with `PackageSqlFiles` and the database manager instead of a raw PostgreSQL source.

### Adapt a cache driver

A 0.4.0 decorator could return the stored value and pass the caller's clock to pruning.

```csharp
// 0.4.0
sealed class WrappedCache(ICacheDriver inner) : ICacheDriver
{
    public Task<string?> ExecuteAsync(CacheOperation operation) =>
        inner.ExecuteAsync(operation);

    public Task<int> PruneAsync(DateTimeOffset now, CancellationToken token = default) =>
        inner.PruneAsync(now, token);
}
```

The new contract requires `Reach` even if you never use distributed locks.
Use `StoreReach.Process` for private memory, `StoreReach.Machine` for files shared by processes on one host and `StoreReach.Everywhere` for a store shared across servers.
A wrapper should report its underlying driver's reach and blocking behavior.

```csharp
sealed class WrappedCache(ICacheDriver inner) : ICacheDriver
{
    public StoreReach Reach => inner.Reach;
    public bool BlocksThreads => inner.BlocksThreads;

    public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken token = default) =>
        inner.ExecuteAsync(operation, token);

    public Task<int> PruneAsync(CancellationToken token = default) =>
        inner.PruneAsync(token);
}
```

For a storage implementation, replace comparisons against string verbs with `CacheVerb` cases.
Use `operation.Lifetime` instead of subtracting `Now` from `Until`.
Compute expiry and pruning against the store's clock and report both the value and remaining lifetime.
Keep locks separate from data when clearing entries.
Implement a health check if the backend needs tables or credentials.

### Register queue locks separately

In 0.4.0 the backend selected a preferred connection and created its own lock store.
These examples take an existing queue driver and a compatible lock store supplied by the package.

```csharp
// 0.4.0
sealed class ReportsBackend(IQueueDriver driver, IAtomicStore locks) : IQueueBackend
{
    public string PreferredAtomicConnection => "reports";
    public QueueConnection CreateConnection(IServiceProvider services) => new("reports", driver);
    public IAtomicStore CreateAtomics(IServiceProvider services) => locks;
}
```

Remove `PreferredAtomicConnection` and `CreateAtomics`.
Leaving these methods in place can compile, but the framework never calls them.
Implement `FindConnection` to describe the queue without opening a connection.
Return null from both discovery and creation when the backing service is unavailable.
This example registers a permanently available backend and offers its locks only when the reports queue is the default.

```csharp
sealed class ReportsBackend(IQueueDriver driver) : IQueueBackend
{
    public (string Name, StoreReach Reach)? FindConnection(IServiceProvider services) =>
        ("reports", driver.Reach);

    public QueueConnection CreateConnection(IServiceProvider services) => new("reports", driver);

    public static void Register(IServiceCollection services, IQueueDriver driver,
        StoreReach reach, Func<IServiceProvider, IAtomicStore> createLocks)
    {
        services.AddDriverName<QueueConnection>("reports");
        services.AddSingleton<IQueueBackend>(new ReportsBackend(driver));
        services.AddAtomicStore(new AtomicStoreCandidate(
            2,
            provider => QueueServiceProvider.DefaultConnection(provider) == "reports" ? reach : null,
            createLocks));
    }
}
```

Call `ReportsBackend.Register` from your provider with a driver that connects lazily.
Pass the actual reach of the lock store and a factory that creates it without connecting or resolving `IAtomicStore` again.
Use `Larasharp.Framework.Foundation` for `AtomicStoreCandidate` and `AddAtomicStore`.
Import `Larasharp.Framework.Configuration` and `Microsoft.Extensions.DependencyInjection` for the registration extensions.
The lowest order covering every required reach wins.
An explicitly registered `IAtomicStore` takes precedence and must still cover every queue.
Do not offer process-local locks for a shared queue.

### Deliver prepared broadcast messages

In 0.4.0 a forwarding driver passed the raw payload, channels and event name separately.
Here is the delivery method inside a driver with an `IBroadcastDriver inner` field.

```csharp
// 0.4.0
public Task BroadcastAsync(IReadOnlyList<string> channels, string eventName,
    IReadOnlyDictionary<string, object?> payload, string? socketId = null,
    CancellationToken cancellationToken = default) =>
    inner.BroadcastAsync(channels, eventName, payload, socketId, cancellationToken);
```

Forward the prepared message as a unit.
Keep the authorization method and the driver's registered name.

```csharp
sealed class ForwardingDriver(IBroadcastDriver inner) : IBroadcastDriver
{
    public string Name => "forward";

    public Task BroadcastAsync(BroadcastMessage message, CancellationToken cancellationToken = default) =>
        inner.BroadcastAsync(message, cancellationToken);

    public Task<BroadcastAuthResult> AuthorizeAsync(string channelName, string socketId,
        object? channelData = null, CancellationToken cancellationToken = default) =>
        inner.AuthorizeAsync(channelName, socketId, channelData, cancellationToken);
}
```

For a network transport, iterate `message.Deliveries` and send each `delivery.DataJson` unchanged to only `delivery.Channels`.
Preserve `message.EventName` and exclude `message.SocketId` when supplied.
Encrypted channels have separate deliveries because each uses its own key.
Never serialize an already encrypted delivery again or send one channel's data to another.
