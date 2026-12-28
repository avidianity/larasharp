# Upgrade from 0.4.0

## Plan the cutover

1. Back up the database and rehearse the migration on a copy.
   Drain queued work whose serialized payloads will change.
   Stop every old web process, worker and scheduler before starting any new process.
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

## Packages

Use the same release for all Larasharp packages.
Keep the `Larasharp.Framework` namespace prefix in C#.

| Previous reference | Replacement |
| --- | --- |
| `Larasharp.Framework` | `Larasharp.Bootstrap` |
| `Larasharp.Database` alone for PostgreSQL | Add `Larasharp.Database.Postgres` |
| `Larasharp.Cache.Postgres` | `Larasharp.Cache.Database` and the selected database driver |
| `Larasharp.Queue.Postgres` | `Larasharp.Queue.Database` and the selected database driver |
| `Larasharp.Hashing` alone | Add `Larasharp.Hashing.Bcrypt` or `Larasharp.Hashing.Argon2` for the algorithms you use |
| `Larasharp.Broadcasting` alone for hosted or encrypted channels | Install `Larasharp.Broadcasting.Pusher` for Pusher or Reverb and ensure `Larasharp.Broadcasting.Encryption` is available for encrypted channels |

Check the [package directory](modules.md#package-directory) for every selected driver, including Redis, SQLite, Azure, JWT and database notifications.
The installer includes only selected drivers.
Install the package before switching drivers.
With `--database none`, the installer omits migrations and refuses database cache and queue choices.
Update service definitions and container entry points from `MyApp.dll` to `MyApp.Host.dll` when adopting the new host assembly name.

## Startup and configuration files

Compare your host against a fresh application with the same drivers.
Copy [Packages.cs](../bootstrap/Packages.cs), change its namespace and add `.WithPackages(Packages.All)` to the application builder.
Keep the generated package list separate from application providers.
Replace `ApplicationOptions.Load`, `ApplicationOptionsBuilder` and `ApplicationOptions` injection with a single `SettingsStore` and typed records.
Use the new [configuration files](../config) and call their methods from [WithConfig](../bootstrap/Application.cs).
Move HTTP overrides from `AppConfig.ConfigureHttp` to `HttpConfig`.

For example, replace a SQLite tenancy directory override on `TenancyOptions` with this call inside database configuration.
Add the SQLite package and import `Larasharp.Framework.Database`.

```csharp
settings.Change<SqliteSettings>((sqlite, env) => sqlite with
{
    DatabaseDirectory = env.String("DB_SQLITE_DIR", "database/tenants"),
});
```

Rename `TENANCY_SQLITE_DIR` to `DB_SQLITE_DIR` and preserve the existing path.
The SQLite package already reads this key when you use its built-in defaults.

In hand-built hosts, register one store instance and finish all changes before the first settings read.
Use `AddSettings<T>()` for package records.
Do not register competing stores or supply settings through arbitrary factories.
Use `settings.Change<T>` instead of callbacks on OAuth and tenancy providers.
Database, Redis, OAuth and tenancy providers support parameterless construction.
Read environment inputs through the store's `Env`.
See [configuration](configuration.md) for the registration sequence.

## Settings

Replace dotted repository lookups and builder setters with injected records from the owning package.

| Old keys or members | Read or change |
| --- | --- |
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
| `services.slack.webhook_url`, `NotificationTransport` | `NotificationSettings` |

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
Register an `INotificationStore` before using the database channel.
It throws when the store is missing.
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
Pass the driver after the data source in `SqlSession.RunAsync`.
Replace migration command overloads taking a connection string with driver-backed connections.

Move application queries to `database/queries/<driver>/` and migrations to `database/migrations/<driver>/`.
Change `SqlFileCatalog.Read(directory, name)` to `SqlFileCatalog.Read(directory, driver, name)`.
Application queries cannot override framework migration SQL.
Supply any application-specific audit SQL yourself.
Publish migrations inside the application and review them before applying them.

```sh
dotnet run --project app -- migrations:publish
dotnet run --project app -- migrate
```

Include the jobs migration for SQLite even with the sync queue.
Do not depend on PostgreSQL cache traffic to create tables.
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
Handle HTTP 503 when rate limit or idempotency storage fails.

Replace `JwtOptionsLoader` with the settings store.
Configure signing material for `AUTH_GUARD=jwt` and remove `JWT_PUBLIC_KEY` for HS256.
Supply valid OAuth keys and an HTTPS issuer when `APP_URL` uses plain HTTP.
Workers and commands also validate these settings.
Register JWT explicitly in `TestApplication` when needed.
Declare custom guard names with `services.AddDriverName<IAuthGuard>("name")`.

Check central URLs and OAuth issuers separately from tenant hostnames.
Accept tenant headers only on listed or owned hosts.
External Cells issuers must set `JwtTokenService.RevocationPlace` to `"database"` and include tenant scope as described in [Cells](cells.md#revoked-tokens).

Resolve hashers through `IHashManager.Driver(name)` or keyed `IHasher`.
Pass a default driver name and drivers or use dependency injection to construct `HashManager`.
Match driver name casing and set `HASH_DRIVER` if no package supplies a default.
Check existing Argon2 hashes against [resource limits](hashing.md).
Each driver's `Info` and `IsHashed` recognize only that driver's hashes.

## Broadcasting

Set `BROADCAST_WEBSOCKET_KEY` and `BROADCAST_WEBSOCKET_SECRET` outside local and testing environments when selecting or mapping WebSockets.
Pusher and Reverb credentials do not supply these settings.
Use a tenant-aware server for tenant traffic.
Fix conflicting socket credentials (4001) and unsupported protocol versions (4007).
Remove reserved `larasharp:` event names and malformed protected channel prefixes.

Move encrypted clients from AES-GCM to Pusher-compatible NaCl secretbox.
Use `BroadcastEncrypter` instead of payload helpers on `BroadcastSigning`.
Remove `PusherBroadcastOptions.Encrypted`.
Forward encrypted Redis payloads unchanged and never send raw payloads to encrypted hub channels.
Implement `IBroadcastDriver.BroadcastAsync(BroadcastMessage, CancellationToken)` and let the broadcaster prepare delivery.
Remove encrypter arguments from driver constructors and read `BroadcastRecord.PlainPayload` in tests.

## Commands and exit codes

Treat unexpected command failures as exit code 1.
Read the log for details instead of parsing console error text.
Use `about` to detect invalid settings and unregistered drivers.
Handle an unknown maintenance state when the store cannot be read.
Use `config:show` for masked diagnostics even when application settings are invalid.

Resolve package commands through the registry instead of referencing handler types.
Replace `ConsoleServiceProvider.CommandTypes` with `CommandEntries`.
Return `IReadOnlyList<CommandEntry>` from `ICommandProvider.Commands`.
Replace `UseEvents` with `UseObserver` and register an `IFailureDescriber` for safe errors.
Do not cast `ConsoleCommandRunner` to `IScheduledCommandRunner`.
Database commands build a container but skip boot, as do installation commands such as `oauth:install` and `tenant:install`.
Commands with `Boots = false` do not emit starting or finished events.

## Custom drivers and packages

Rebuild against the new packages and follow the [driver guide](modules.md#add-a-database-cache-driver).
Import the subsystem namespace for database session context, migration and transaction options, SQL attributes and translation records, HTTP cookies, mail and notification extensions, and Redis connection options.
Keep interfaces under `Contracts`.
Implement `IIsolationScope.Capture()` for background work.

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
  Accept `TimeSpan` delays on push and release.
  Implement `PostponeAsync` to restore the attempt count.
  Bound pop and push operations internally because shutdown can pass `CancellationToken.None`.
  Replace `PostgresCache` with `DatabaseCache(PackageSqlFiles)`.
  Construct database queue, failed job, atomic and batch backends with `PackageSqlFiles` and the database manager instead of a raw PostgreSQL source.
