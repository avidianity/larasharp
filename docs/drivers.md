# Cache and storage drivers

Construct one `DriverSelection` per application or isolated test scope.
Pass the configured default store and disk names to its constructor.
Set `Database`, `Redis`, `Container` and `LocalDirectory` only for configured drivers.
The caller owns client lifetimes.
Missing clients and unknown names raise `InvalidOperationException`.
Use `Store(name)` or `Disk(name)` to override a default.

## Cache

Pass the selected backend, a unique application scope and a UTC clock delegate to `CacheStore`.
All operations use that scope.
Use an independent `ArrayCache` per test.
The `null` driver discards writes, returns misses and zero increments, and never grants locks.

Run `PostgresCache.InitializeAsync()` during setup before using the `database` store.
PostgreSQL stores values and leases in the unlogged `framework.cache_entries` table.
Schedule `PruneAsync(now)` to reclaim expired rows across scopes.
The `redis` store requires Redis 7.4 or newer with hash field expiration and scripting.
It keeps each scope's values and deadlines in the same cluster slot.
Use synchronized clocks on all clients.
Redis also expires fields using server time.

Use positive millisecond TTLs.
`IncrementAsync` starts absent counters at one and preserves existing deadlines.
Store counters as canonical signed decimal integers.
`RememberAsync` computes misses without serializing concurrent factories.
`AddAsync` atomically inserts only missing or expired entries.
`AcquireAsync` returns a random owner token or null.
Release with the same key and token in a finally block.
`ClearAsync` preserves leases.
A lease can expire during work or disappear on backend failure.
Keep durable invariants in the system of record.

## Storage

Construct `StorageDisk` with a backend, a distinct HTTPS directory URL ending in a slash, a random per-disk key of at least 32 bytes and a UTC clock delegate.
Use `MemoryStorage` as an isolated fake.
Use `GeneratePath` for new objects.
Paths accept ASCII letters, digits, dots, underscores and hyphens in slash-separated segments.
Empty segments and dot traversal are invalid.
Uploads read from the current stream position and leave the input open.
Dispose returned streams.
Missing reads return null.

Use a private Azure container and supply an authenticated `BlobContainerClient`.
Keep local roots outside the web root in trusted directories writable only by the application.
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

## Contract tests

Run `dotnet run --project tests/Larasharp.Tests`.
Set these environment variables to enable the external contracts.
Use only isolated disposable services.

- `DRIVER_POSTGRES` accepts an Npgsql connection string with permission to create tables and indexes.
- `DRIVER_REDIS` accepts a StackExchange.Redis configuration string.
- `DRIVER_AZURE` accepts a Blob Storage connection string with permission to create and delete test containers.

The Blob contract runs against Azurite or an isolated Azure account.
It checks authenticated operations and denies anonymous container access.
