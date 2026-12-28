# Configuration

`Larasharp.Configuration` loads and validates private environment files, exposes strict typed configuration values, encrypts `.env` files for source control, and manages maintenance mode.

## Environment loading

Without `APP_ENV`, the host loads `.env`.
When `APP_ENV` is set to `local`, `testing`, `staging`, or `production`, `EnvironmentSelection.Load` selects `.env.<environment>` when present or falls back to `.env`, rejecting any mismatch between `APP_ENV` and the file.
At startup, process environment variables override values loaded from `.env`, and when no `.env` file exists on disk (such as in container deployments), the host boots directly from the process environment when `APP_NAME` is set.
Code that calls `SettingsStore.Load(path, overrides)` itself gets only the file and its own overrides.
Private files must have owner-only permissions (`0600` on Unix or an owner-only ACL on Windows) and cannot be symbolic links.
Run `env:init` to create an owner-only `.env` file from `.env.example` with a fresh 32-byte signing key.

## App options

`AppOptions` parses `APP_NAME`, `APP_ENV`, and optional `APP_DEBUG` (default `false`), `APP_MULTI_SERVER` (default `false`), `MAINTENANCE_DRIVER` (`file` or `cache`, default `file`), `APP_URL`, `APP_TIMEZONE` (default `UTC`), `APP_LOCALE` (default `en`), and `APP_FALLBACK_LOCALE` (default `en`).
Set `APP_INSTANCE` only when several installations of one application share a database or a Redis server; see [scaling.md](scaling.md#several-installations-of-one-application).
Check the active environment with `IsLocal`, `IsTesting`, `IsStaging`, `IsProduction`, or `IsEnvironment(...)`.
`CookieDefaultsOptions` (`Larasharp.Framework.Http.Cookies`) parses `COOKIE_PATH`, `COOKIE_DOMAIN`, `COOKIE_SECURE`, `COOKIE_HTTP_ONLY`, and `COOKIE_SAME_SITE` (see [cookies.md](cookies.md)).

## Typed configuration repository and nested configs

Use `WithConfig(settings => ...)` in `bootstrap/Application.cs` to change settings before providers register.
For application settings, implement `ISettings<T>` on a record, register it with `services.AddSettings<T>()` and inject the record.
Read secrets with `env.OptionalSecret` in the record's `Read` method.
Use `settings.Change<AppOptions>((app, _) => app with { Locale = "fr" })` to change a default.
Only `APP_INSTANCE` sets the installation name.
For dotted lookups, `settings.Section("billing", new() { ["currency"] = "USD" })` supplies `billing.currency` to `IConfigRepository`.
The repository also exposes nonblank environment keys.
Use `AppOptions.Name` for the application name.
Read values with strict getters that throw on missing values or type mismatches: `String`, `Integer`, `Float`, `Boolean`, `Array`, `Enum<T>`, and `Secret`.
Update values at runtime with `Set` or `SetSection`, read subtrees with `Section`, check presence with `Has`, and inspect redacted values with `Masked` (passwords, secrets, tokens, keys, credentials, webhooks, and connection strings mask to `***`).

## Settings of a package

A package owns its settings: one record reads and checks them.

```csharp
public sealed record CourierSettings(string Driver, Secret? Key) : ISettings<CourierSettings>
{
    public static string Section => "courier";

    public static CourierSettings Read(Env env) =>
        new(env.String("COURIER_DRIVER", "log"), env.OptionalSecret("COURIER_KEY"));

    public void Check(IServiceProvider services)
    {
        services.CheckDriver<ICourier>("COURIER_DRIVER", Driver);
        if (Driver == "express" && Key is null)
            throw SettingsError.Missing("COURIER_KEY");
    }
}
```

- The provider of the package calls `services.AddSettings<CourierSettings>()`, which makes the record available for injection.
  A host without `ConfigurationServiceProvider` registers its `SettingsStore` instance first with `services.AddSingleton(store)`.
  In this host, finish changes before the container resolves the first settings record.
  Use one instance from `Larasharp.Framework.Configuration` throughout the host.
  A factory is refused, because a provider reads its settings before the container exists.
  After building the provider, call `ConfigurationServiceProvider.CheckSettings(provider)` if the host skips provider boot.
  Use `store.ForDisplay` only for diagnostic copies such as `config:show`.
  Register the original store for normal startup checks.
- `Read` only parses, and never demands a value.
  An installed package that the application does not use must not stop the start, and the application can still supply the value in code.
  `Env` reports a text that it cannot parse with the name of the variable, such as `MAIL_PORT must be a whole number.`
- `Check` demands what the selected driver needs, and checks rules such as ranges.
  It runs at startup, when all providers are registered, and sees the final values after every change of the application.
  `CheckDriver` names the missing package, such as `CACHE_STORE=redis needs package Larasharp.Cache.Redis.`
  Startup and `about` report unregistered drivers together, one setting per line.
  For any other unknown name it hides the value, because the text can be a secret, and lists the registered drivers: `HASH_DRIVER names a driver that no installed package registers. Registered: argon2id, bcrypt.`
- Call `CheckDriver` in `Check` when the name must always belong to a registered driver.
  Call it in the package's own factory when an application may replace the selected service, as with `IMailTransport`.
  `Check` then resolves the service, so a wrong name still stops the start, and a service of the application needs no known name.
  The constructor of such a service must not open a connection.
- The command `about` runs every `Check` without starting the application, and fails on a wrong setting.
- Two packages cannot use the same section name.
- `config:show courier` lists every variable that the section read, and hides the secrets.
  Read a secret with `OptionalSecret`, because a value that `String` or `List` reads is shown.
  URLs with a login, query string or fragment are always hidden.

A test needs no host to read and check the settings:

```csharp
var settings = new SettingsStore(new Dictionary<string, string> { ["COURIER_DRIVER"] = "express" }).Get<CourierSettings>();
var error = Assert.Throws<InvalidDataException>(() => settings.Check(services));
```

The store reads only the variables that it receives, never the environment of the process.

An application changes the settings in a file under `config/`, before the providers register:

```csharp
settings.Change<MailSettings>((mail, env) => mail with { Mailer = env.String("MAIL_MAILER", mail.Mailer) });
```

Cache, Queue, Redis, Database, Filesystem, Mail, Logging, Telemetry, Broadcasting, Notifications, Authentication, JWT, OAuth, Tenancy, Http, and Hashing use package settings.
Inject `DatabaseOptions`, `PostgresSettings`, `SqliteSettings`, `LogOptions`, `TelemetryOptions`, `BroadcastOptions`, `PusherBroadcastSettings`, `RedisBroadcastOptions`, `NotificationSettings`, `AuthOptions`, `JwtOptions`, `OAuthOptions`, `TenancyOptions`, `CookieDefaultsOptions`, `RateLimitOptions`, `HashingOptions`, `BcryptOptions`, or `ArgonOptions` to read the settings of an installed package.
Inject `StorageOptions` from `Larasharp.Framework.Filesystem` for the disk, shared directory flag, file URL and signing key.
Use `settings.Change<StorageOptions>` to override these settings before startup.
Use `AzureStorageOptions` for the connection and container when you install `Larasharp.Filesystem.Azure`.
Only the selected Azure disk requires both values.
Run `config:show filesystem` for both sections or `config:show filesystem.azure` for Azure alone.
The repository keeps the original environment keys and no longer adds `filesystem.*`, `filesystems.*` or `services.azure.storage_container` aliases.

Read `CacheOptions.Store`, `QueueOptions.Connection` and `RedisOptions.Connection` from their respective packages.
Pass `settings` to `CacheConfig.Configure` and `QueueConfig.Configure`.
Use `settings.Change<CacheOptions>((cache, _) => cache with { Store = "array" })` to select a store in code.
The repository no longer seeds `cache.*` or `queue.*` aliases.
Run `config:show redis` to inspect the masked connection.

Use `AuthOptions.Guard` instead of the old repository keys `auth.guard` and `auth.defaults.guard`.
Run `config:show auth` to see the guard and JWT settings together.
A section filter skips other package settings.
At startup the host checks the settings registered for injection, including replacements supplied by the application.
Use `env.SecretList` for comma-separated secrets such as previous signing keys.
The other subsystems still have a property on the `config` object.

> Breaking change: `broadcasting.*`, `cookies.*`, `database.*`, `hashing.*`, `logging.*`, `rate_limits.per_minute`, `telemetry.enabled`, and `services.slack.webhook_url` are no longer seeded into `IConfigRepository`.
> Inject the package settings records instead (`DatabaseOptions`, `PostgresSettings`, `SqliteSettings`, `BroadcastOptions`, `PusherBroadcastSettings`, `RedisBroadcastOptions`, `CookieDefaultsOptions`, `RateLimitOptions`, `HashingOptions`, `BcryptOptions`, `ArgonOptions`, `LogOptions`, `TelemetryOptions`, `NotificationSettings`).

## Encrypted environment files

Encrypt `.env` or `.env.<environment>` using authenticated AES-256-GCM with `env:encrypt`.

```bash
dotnet run --project app -- env:encrypt --env=production --prune
dotnet run --project app -- env:decrypt --env=production --key=base64:...
```

When `--key` is omitted on `env:decrypt`, the command reads `LARASHARP_ENV_ENCRYPTION_KEY`.
Decrypted files are created directly with owner-only permissions.

## Maintenance mode

Toggle maintenance mode with `down` and `up` through the async `IMaintenanceMode` service.
By default (`MAINTENANCE_DRIVER=file`), state is stored in `storage/framework/down` (`FileMaintenanceMode`).
For multi-server deployments, set `MAINTENANCE_DRIVER=cache` (`CacheMaintenanceMode`), which stores state in a dedicated `maintenance:<APP_NAME>:<APP_ENV>` cache scope that `cache:clear` and `CacheStore.ClearAsync()` never delete; see [scaling.md](scaling.md).

```bash
dotnet run --project app -- down --secret=my-token --retry=60 --except=/health
dotnet run --project app -- up
```

While active, `MaintenanceModeMiddleware` returns the configured status (default `503`) with `Retry-After` in JSON or TOON.
Requests matching `--except` paths, carrying `X-Maintenance-Secret`, presenting the signed `larasharp_maintenance` cookie, or visiting `/{secret}` (which sets the signed cookie and redirects to `/`) bypass maintenance mode.
With `MAINTENANCE_DRIVER=cache`, each process caches the maintenance state for 1 second, bounds refresh waits (250 ms when a state is known, 1 second when unknown), logs outage and recovery once, keeps the last known state during cache outages, and fails open (serves as live) if the cache is unreachable before any state has been observed.
Both drivers apply to HTTP requests, `schedule:run` and `schedule:work` (unless marked `EvenInMaintenanceMode()`), and `queue:work` (unless started with `--force`).

## Diagnostics

- `about [--only=environment,drivers] [--json]` prints application metadata, active drivers, and maintenance state.
- `config:show [key-or-section]` prints the environment inputs read by settings records with secrets masked, optionally filtered by section (`app`, `database`, `cache`, `queue`, `redis`, `filesystem`, `mail`, `notifications`, `logging`, `telemetry`, `broadcasting`, `rate_limits`) or key prefix.
  If code changes `APP_LOCALE=en` to `fr-CA`, the command still shows the input `APP_LOCALE=en`.
