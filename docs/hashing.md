# Hashing

Larasharp provides secure password hashing across Bcrypt, Argon2i, and Argon2id drivers through `Larasharp.Hashing`.
`IHashManager` manages driver selection, custom driver extensions, hash inspection, and zero-dependency telemetry without recording passwords or hash strings.

## Configuration

Set `HASH_DRIVER` in `.env` to choose the default hashing driver.
The default driver is `bcrypt`.

Supported built-in drivers:
- `bcrypt` - produces PHP-compatible `$2y$` hashes using configurable work factor rounds and optional byte limits.
- `argon` (alias `argon2i`) - produces PHC-encoded `$argon2i$` hashes using configurable memory, iterations, and parallelism.
- `argon2id` - produces PHC-encoded `$argon2id$` hashes using configurable memory, iterations, and parallelism.

Environment variables:

```env
HASH_DRIVER=bcrypt
HASH_VERIFY=true
BCRYPT_ROUNDS=12
BCRYPT_LIMIT=72
ARGON_MEMORY=65536
ARGON_THREADS=1
ARGON_TIME=4
```

`BCRYPT_ROUNDS` accepts values from `4` through `31` (default `12`).
`BCRYPT_LIMIT` is optional and rejects passwords whose UTF-8 byte length exceeds the configured limit.
`HASH_VERIFY` defaults to `true` and causes `Check` to reject hashes produced by a different algorithm with `InvalidOperationException`.
`ARGON_MEMORY` configures memory in KiB (default `65536`, equal to 64 MiB), `ARGON_TIME` sets iteration count (default `4`), and `ARGON_THREADS` sets parallelism lanes (default `1`).

## Hashing and Verification

Resolve `IHashManager` (or `IHasher`) from dependency injection or access `ServiceScope.Services.Hash`.

```csharp
var hash = hashManager.Make("plain-text-password");

if (hashManager.Check("plain-text-password", hash))
{
    if (hashManager.NeedsRehash(hash))
    {
        hash = hashManager.Make("plain-text-password");
    }
}
```

Pass `HashParameters` to override driver settings per call without changing global configuration:

```csharp
var bcryptHash = hashManager.Driver("bcrypt").Make("secret", new HashParameters { Rounds = 14, Limit = 72 });
var argonHash = hashManager.Driver("argon2id").Make("secret", new HashParameters { Memory = 32768, Time = 3, Threads = 2 });
```

## Inspecting Hashes

Use `Info`, `IsHashed`, and `VerifyConfiguration` to inspect stored hashes without invoking verification:

```csharp
var info = hashManager.Info(hash);
var known = hashManager.IsHashed(hash);
var matchesDriver = hashManager.VerifyConfiguration(hash);
```

`Info` parses Bcrypt (`$2a$`, `$2b$`, `$2y$`) and Argon2 (`$argon2i$`, `$argon2id$`) strings into `HashInfo` containing `Algorithm`, `AlgorithmName`, and `Options` (`cost` for Bcrypt; `memory_cost`, `time_cost`, and `threads` for Argon2).
Unrecognized strings return `HashInfo.Unknown` with `Algorithm = null`, `AlgorithmName = "unknown"`, and empty options.
`VerifyConfiguration` returns `true` when the hash was produced by the currently configured default driver algorithm.

## Custom Drivers

Register custom drivers at runtime using `Extend`:

```csharp
hashManager.Extend("custom", new CustomHasher());
var customHash = hashManager.Driver("custom").Make("secret");
```

## Telemetry

`Larasharp.Hashing` emits standard `System.Diagnostics` spans and metrics under the `Larasharp.Hashing` source and meter:
- Spans: `hash.make`, `hash.check`, and `hash.needs_rehash` with tags `hashing.operation` and `hashing.driver`.
- Metrics: `hashing.operations` and `hashing.duration` (ms) with tags `hashing.operation` and `hashing.driver`.
Passwords and encoded hashes are never attached to spans, metrics, or error tags.
