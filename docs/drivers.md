# Cache and storage drivers

Inject `CacheStore` and `StorageDisk` for the defaults selected by `CACHE_STORE` and `FILESYSTEM_DISK`.
Inject `CacheManager` or `FilesystemManager` to select a named driver.
The managers use the application clock and share each named driver within one application.
Unknown names and missing dependencies raise `InvalidOperationException`.

```csharp
services.AddCacheDriver<ArrayCache>("scratch");
services.AddFilesystemDriver<MemoryStorage>("uploads");
```

Use `cache.Store("scratch")` and `files.Disk("uploads")` in a service that receives both managers.
Register a custom `ICacheDriver` or `IFilesystemDriver` the same way.
Use only singleton-safe dependencies in driver constructors.
The providers call `IInitializable.InitializeAsync` during boot for default drivers that implement it.
Named drivers initialize on first use through a store or disk.
Concurrent operations share initialization for each instance.
A later operation retries a failed or canceled initialization.
The service container disposes drivers it creates when the application shuts down.
If you register an existing instance, you own its disposal.
Each application gets independent in-memory drivers.
When an `IIsolationScope` is active, `CacheStore` and `StorageDisk` add its value to every key and path before they call the driver.
A driver that you call directly gets no such prefix.
Register `ArrayCache` or `MemoryStorage` under the configured name to replace a default during testing.

## Cache

Pass the selected backend, a unique application scope and a UTC clock delegate to `CacheStore`.
All operations use that scope.
The `array` driver uses `Microsoft.Extensions.Caching.Memory.MemoryCache` for in-process expiration scanning, memory-pressure compaction, optional `SizeLimit`, and `IMeterFactory` metrics, wired to the application clock in dependency injection.
Use an independent `ArrayCache` per test.
The `null` driver discards writes, returns misses and zero increments, and never grants locks.

A custom cache driver must declare its reach (process, machine or everywhere).
It receives a scoped key, a verb, a value, an optional lifetime and an optional expected value.
Return a `CacheEntry` with the value and remaining lifetime, or null for misses, rejected conditions and clears.
The driver measures time, so an application clock cannot shorten a lease.
A lifetime must be between one millisecond and 36,500 days.
An increment preserves the end of a live window.
Without a lifetime it never creates a counter.
Only the owner can replace or release an entry by matching its current value.
Only `data:` scopes support clearing.

Install `Larasharp.Cache.Database` for PostgreSQL or SQLite.
Run `dotnet run --project app -- migrations:publish` and `dotnet run --project app -- migrate` before selecting the PostgreSQL store.
PostgreSQL keeps cached values in the unlogged table `framework.cache_entries` and locks in the logged table `framework.cache_locks`.
A crash clears cached values and preserves unexpired locks.
Rolling back the migration retains both tables for older applications.
SQLite manages its own cache file beside the application database.
HTTP request limits and idempotency claims share the cache connection pool and survive a rollback of the caller.
PostgreSQL opens at most four connections in this pool, or fewer if the configured maximum is lower.
Each HTTP cache operation has a two-second cancellation deadline, including time spent waiting for a connection.
The [queue and scheduler](jobs.md) choose one lock store for all connections.
A configured cache can provide it when the queue packages do not already supply a suitable store.
Even with `CACHE_STORE=array`, a configured database can supply shared locks through `Larasharp.Cache.Database`.
The array and null stores keep HTTP limits and claims in memory.
Queue locks, counters and restart signals can use the configured cache when it reaches every queue worker.
These keys share the application name and environment across instances.
Database-backed locks use the logged `cache_locks` table and survive `cache:clear`.
Schedule `cache:prune` hourly to remove expired rows from both tables.

The Redis store requires Redis 7.4 or newer with hash field expiration and scripting.
It keeps each data scope in one hash and each lock in its own key.
Redis measures all lifetimes.
The new key layout starts with an empty cache.

Redis lock keys changed, and PostgreSQL locks moved from `framework.cache_entries` to `framework.cache_locks`.
Old and new processes can acquire the same lock simultaneously.
For either store, stop all old web servers, workers and schedulers before starting any new process.
For PostgreSQL, run `dotnet run --project app -- migrations:publish` and `dotnet run --project app -- migrate` before starting the web server, workers or scheduler.
Grant the application login schema usage and SELECT, INSERT, UPDATE and DELETE on both cache tables.

When `REDIS_CONNECTION` is set, inject `StackExchange.Redis.IDatabase` for application keys.
It prefixes keys with `application:<APP_NAME>:<APP_ENV>:`.
Installations with different [`APP_INSTANCE`](scaling.md#several-installations-of-one-application) names share this prefix.
Choose distinct application names when sharing a Redis database.
The raw `ConnectionMultiplexer` bypasses this prefix.
Cache and queue drivers manage their own namespaces.

Use positive millisecond TTLs.
`IncrementAsync` starts absent counters at one and preserves existing deadlines.
Store counters as canonical signed decimal integers.
`RememberAsync` serializes cold-key computations across concurrent callers and servers through an internal lock namespace (30-second lock TTL, 5-second bounded wait fallback, 25 ms to 250 ms exponential backoff with jitter) while warm hits cost a single read with no lock round trip.
Factory failures release the lock immediately without caching the error, cancelling one caller does not cancel others, reentrant calls for the same key compute directly without deadlocking, and the `null` driver computes directly.
`FlexibleAsync` serves a stale value at once and computes the next one in the background.
The background refresh keeps the tenant of the caller, but not its transaction, its request or its services, because the caller can finish first.
Give it a factory that receives services when the factory needs any; they belong to a new scope that lives until the factory finishes:

```csharp
var total = await cache.FlexibleAsync("total", TimeSpan.FromMinutes(1), TimeSpan.FromHours(1), static services =>
    services.GetRequiredService<IDatabaseConnection>().ScalarAsync<long>($"select count(*) from orders"));
```

A failed refresh writes an error to the log and keeps the stale value until its lifetime ends.
`AddAsync` atomically inserts only missing or expired entries.
`AcquireAsync` returns a random owner token or null.
Release with the same key and token in a finally block.
`ClearAsync` preserves leases.
A lease can expire during work or disappear on backend failure.
Keep durable invariants in the system of record.

## Storage

Construct `StorageDisk` with a backend, a distinct HTTPS directory URL ending in a slash, a random per-disk key of at least 32 bytes and a UTC clock delegate.
Expose a download controller only for disks your application serves.
The default disk keeps the configured origin.
`FilesystemManager` derives separate signing keys and prefixes named disk paths with `~` and the escaped disk name.
For example, map `/files/~array/{**path}` to `SignedDownload.DownloadAsync(HttpContext, files.Disk("array"), options)`.
Map `/files/{**path}` to the default disk; [runtime.md](runtime.md) shows the full controller.
Only route explicitly allowed names.
Regenerate existing named disk links after changing routes.
Custom drivers must enforce `publicOnly` on reads, even when the caller knows a private path.
Use `GeneratePath` for new objects.
Paths accept ASCII letters, digits, dots, underscores and hyphens in slash-separated segments.
Empty segments and dot traversal are invalid.
Uploads read from the current stream position and leave the input open.
Dispose returned streams.
Missing reads return null.
Built-in disks expose seekable streams that start at payload byte zero.
`SizeAsync(path)` returns payload bytes or null for a missing object.
For forward-only streams it reads the entire payload with a bounded buffer.
Custom drivers must expose stream length to support this method.
`CopyAsync(source, destination)` preserves visibility and overwrites the destination.
`MoveAsync(source, destination)` deletes the source after a successful copy.
Both return false for a missing source and reject identical paths.
Moves are not atomic.
Serialize source writes and handle a failed delete leaving both copies.

Use a private Azure container and supply an authenticated `BlobContainerClient`.
Keep local roots outside the web root in trusted directories writable only by the application.
In multi-server deployments (`APP_MULTI_SERVER=true`), local storage is refused unless `FILESYSTEM_SHARED=true` confirms that `storage/app` is mounted on a shared filesystem; see [scaling.md](scaling.md).
Local storage hashes logical paths into flat filenames and stores visibility in the first byte.
The application must control the root and its parents throughout each operation.
Local writes replace the destination only after copying completes.

Route the configured HTTPS prefix to `OpenUrlAsync` using the configured origin and incoming path and query.
Return 404 for null results and reject invalid paths.
Prevent shared caching of private responses.
`Url` grants anonymous reads only for public objects.
`TemporaryUrl` signs a path and expiry for application-mediated access, including private files.
Replacing an object preserves unexpired links to that path.
Use a fresh generated path to avoid reusing links.
Never expose the unrestricted `GetAsync` method through the public route.

## Readiness

The `cache` and `filesystem` checks probe only the default store and disk.
Each requests cancellation after five seconds.
Local storage checks that its root exists and is not a link.
It does not create temporary files or test write permissions.
Azure checks whether the container exists.
Custom drivers can implement `IHealthCheck` to participate.
Return a description that names the setting to fix, because a failed startup [shows it](http.md#pipeline).
Drivers without a probe pass readiness after successful resolution and initialization.

## Fakes

Call `CacheFake.Register(services)` or `FilesystemFake.Register(services)` after driver registration to replace all default and named drivers with an in-memory fake, or pass a store or disk name (`CacheFake.Register(services, "redis")`, `FilesystemFake.Register(services, "uploads")`) to fake one driver.
`CacheFake` records full operation history (`Operations`) across puts, adds, increments, forgets, clears, and locks, even after expiry or removal.
Use `AssertPut`, `AssertPutTimes`, `AssertNotPut`, `AssertAdded`, `AssertNotAdded`, `AssertIncremented`, `AssertForgotten`, `AssertNotForgotten`, `AssertCleared`, `AssertLocked`, `AssertLockReleased`, and `AssertNothingPut`.
Call `fake.Scoped(segment)` to narrow assertions to a nested `CacheStore.Scoped(segment)` scope while keeping the parent fake's full history.
`FilesystemFake` provides `Files`, `AssertExistsAsync` (presence, UTF-8 text, or bytes), `AssertVisibilityAsync`, `AssertMissingAsync`, `AssertDirectoryEmpty`, `AssertEmpty`, and `AssertCount`.

## Contract tests

Run `dotnet run --project tests`.
Set these environment variables to enable the external contracts.
Use only isolated disposable services.

- `DRIVER_POSTGRES` accepts an Npgsql connection string with permission to create tables and indexes.
- `DRIVER_REDIS` accepts a StackExchange.Redis configuration string.
- `DRIVER_AZURE` accepts a Blob Storage connection string with permission to create and delete test containers.

The Blob contract runs against Azurite or an isolated Azure account.
It checks authenticated operations and denies anonymous container access.
