# Application runtime

Run commands from the application root or a directory below it.
For example, run `dotnet run --project app -- env:init` from the root.
Keep the application directory private.
The command creates `.env` exclusively with mode `0600` on Unix or an owner-only Windows ACL.
It generates a random 32-byte hexadecimal signing key and never overwrites an existing file.

Run `env:init` before starting the server.
Without process `APP_ENV`, the host reads `.env`.
Set `APP_ENV` to `local`, `testing`, `staging` or `production` to select `.env.<environment>` when present.
The host falls back to `.env` and rejects any mismatch between the selected environment and file.
Every other process environment variable overrides the value of the file; see [configuration](configuration.md#environment-loading).
Only `about`, `up` and `down` can read sample defaults without a private file, and only for local use.
With `MAINTENANCE_DRIVER=cache`, `up` and `down` need the private file or a complete process environment.
Process environment variables override these defaults too.
Replace the sample database password and configure PostgreSQL before starting production.
The server checks connectivity at startup in production.
When a check fails, the server does not start, and the last lines of its output name the reason and the settings to check.
Local applications may omit all database settings unless they select a database driver.
The loader takes each value of the file as it is written, and does not expand variables in it.

## Commands

- `about [--only=environment,drivers] [--json]` prints application name, environment, drivers, and maintenance state.
  It fails on a wrong setting with the same error as the server, but boots no provider and starts no worker.
  It opens no connection, except with `MAINTENANCE_DRIVER=cache`: then it reads the maintenance state from the cache store.
  A missing PostgreSQL cache table, SQLite cache file or SQLite cache table reports `maintenance: up` without creating storage.
  If the maintenance driver fails or takes longer than 5 seconds, the command reports `maintenance: unknown`.
  Standard error names the selected maintenance driver and gives the reason.
  An inaccessible directory leaves the state unknown even when the maintenance file might be absent.
  The exit code stays `0`.
  A running server treats such a failure differently: it keeps the last known state, or serves requests when it knows none.
  Standard output holds only the result, so `--json` stays valid JSON; logs go to standard error.
- `config:show [key]` identifies the selected file, lists parsed settings (optionally filtered by section or prefix) and masks secrets.
- `env:encrypt` and `env:decrypt` encrypt and restore `.env` files with authenticated AES-256-GCM; see [configuration](configuration.md).
- `down` and `up` toggle maintenance mode (backed by `MAINTENANCE_DRIVER=file` or `cache`) with optional secret bypass, `Retry-After`, and path exclusions.
  Both commands resolve `IMaintenanceMode` and normally start the host only for `CacheMaintenanceMode`.
  If application registration fails, they use the services already registered without starting the host.
  After a successful change, the warning on standard error names the implementation and the configured driver or application override.
  A directory at `storage/framework/down` is an invalid maintenance marker and makes `about` report `maintenance: unknown`.
  If they cannot access maintenance storage, they fail.
- `pail` follows the UTC daily log in `storage/logs` until Ctrl+C.
- `cache:clear` clears the selected cache for the application name and environment.
  An array cache lives only in its own process.
- `cache:prune` removes expired entries from the selected cache store.
  Schedule it hourly when using the database store to reclaim rows that are never read again.
- `make:migration create_items` creates a timestamped SQL file under `database/migrations/<driver>`.
- `migrations:publish` writes the migrations of the installed packages that the application does not have yet.
- `migrate:status` lists batches and pending migrations.
- `migrate` applies pending migrations.
- `migrate:fresh` rebuilds the database and destroys existing data.
  Run it only against a disposable local or testing database.
- `db:seed` runs the seed script in local or testing environments.

## Drivers and diagnostics

Use `MAIL_MAILER` to select a keyed mail transport.
Set `NOTIFICATION_TRANSPORT` separately to select the notification transport.
When omitted, notifications use `log`.
Both notification transports forward email through the [selected mailer](mail.md), including SMTP and SendGrid.

> `NOTIFICATION_TRANSPORT` defaults to `log`, even when `MAIL_MAILER=array`.
> Set `NOTIFICATION_TRANSPORT=array` explicitly when you want the in-memory notification transport.

Set `CACHE_STORE` to `array`, `null`, `database` or `redis`.
Publish and run the database cache migration before selecting PostgreSQL.
SQLite creates its cache file and tables on the first write.
Reads, pruning and health checks leave missing storage untouched.
A missing file is healthy when the database directory is writable.
Supply a StackExchange.Redis configuration string in `REDIS_CONNECTION` for Redis.
Set `FILESYSTEM_DISK` to `local`, `array` or `azure`.
Local files live under `storage/app`.
For Azure, configure `AZURE_STORAGE_CONNECTION` and `AZURE_STORAGE_CONTAINER` with a private container.

Set `FILESYSTEM_URL` to the public HTTPS directory served by your own download controller.
Match the route prefix and include a trailing slash, for example `https://example.org/private/downloads/`.
Terminate TLS at the server or a trusted reverse proxy.
Keep query strings out of proxy access logs.
Set one `FILESYSTEM_KEY` per environment and share it across all servers in that environment.
`FilesystemManager` derives a separate signing key for each named disk.
Inject `StorageDisk` and call `TemporaryUrl` to share a private file until its deadline.
No download route is registered by default.
Call `SignedDownload.DownloadAsync(HttpContext, disk, options)` from a controller action to stream the file or return 404 for missing files and invalid signatures:

```csharp
using Larasharp.Framework.Filesystem;
using Microsoft.AspNetCore.Mvc;

internal sealed class FilesController(FilesystemManager files, StorageOptions options)
    : Larasharp.Framework.Http.Controllers.Controller
{
    [HttpGet("/files/{**path}")]
    public Task Download() => SignedDownload.DownloadAsync(HttpContext, files.Disk(), options);
}
```

For this route, set `FILESYSTEM_URL` to a URL ending in `/files/`, for example `https://example.org/files/`.
Unsigned requests can read only public files.
The [tenancy](tenancy.md#file-urls) package replaces the host by a hostname of the current tenant.

Resolve `Clock`, `Log`, `CacheStore` and `StorageDisk` within a request or dependency injection scope.
The host shares backends, log files and telemetry across requests.
Completed requests log the status code as a string in `Context.status` without the URL or request body.
See [logging](logging.md) for channel selection, stacks, Slack and custom destinations.
Use severity names such as `info` or `warning` for `LOG_LEVEL` and channel overrides.
Numeric levels are invalid.
Use `LOG_CHANNEL=otel` to export logs and `OTEL_ENABLED=true` to export traces and metrics.
Exported OpenTelemetry signals attach `service.name` from `APP_NAME` and `deployment.environment.name` from `APP_ENV`.
