# Hashing

`Larasharp.Hashing` holds the contract and the manager for password hashing.
Each algorithm comes with its own package.
`IHashManager` manages driver selection, custom driver extensions, hash inspection, and zero-dependency telemetry without recording passwords or hash strings.

## Configuration

Set `HASH_DRIVER` in `.env` to choose the default hashing driver.
When `HASH_DRIVER` is omitted, `Larasharp.Hashing.Bcrypt` supplies `bcrypt` as the default driver through `DefaultHashDriver`.
Each hashing package owns its settings: `HashingOptions` (`Larasharp.Hashing`), `BcryptOptions` (`Larasharp.Hashing.Bcrypt`), and `ArgonOptions` (`Larasharp.Hashing.Argon2`).
An installed driver package that is not selected still validates any settings that are present, because it can verify old hashes, and requires none when omitted.

Supported drivers:
- `bcrypt` - produces PHP-compatible `$2y$` hashes using configurable work factor rounds and optional byte limits (provided by `Larasharp.Hashing.Bcrypt`).
- `argon` (alias `argon2i`) - produces PHC-encoded `$argon2i$` hashes using configurable memory, iterations, and parallelism (provided by `Larasharp.Hashing.Argon2`).
- `argon2id` - produces PHC-encoded `$argon2id$` hashes using configurable memory, iterations, and parallelism (provided by `Larasharp.Hashing.Argon2`).

`Larasharp.Framework` already contains both driver packages.
An application that references `Larasharp.Hashing` on its own adds the package it uses and registers its provider next to `HashingServiceProvider`:

| Package | Provider | Drivers |
| --- | --- | --- |
| `Larasharp.Hashing.Bcrypt` | `BcryptHashingServiceProvider` | `bcrypt` |
| `Larasharp.Hashing.Argon2` | `Argon2HashingServiceProvider` | `argon`, `argon2i`, `argon2id` |

Without its package, the default driver stops the application at startup with an error that names the package:

```text
HASH_DRIVER=argon2id needs the package Larasharp.Hashing.Argon2.
```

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
The highest accepted values are `2097152` (2 GiB) for memory, `100` for iterations, and `64` for lanes; the Argon2 drivers do not recognize a stored hash with a higher cost, and never run it.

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

`Info` and `IsHashed` of the manager ask every installed driver.
On one driver, they know only the hashes of that driver.
`Info` parses Bcrypt (`$2a$`, `$2b$`, `$2y$`) and Argon2 (`$argon2i$`, `$argon2id$`) strings into `HashInfo` containing `Algorithm`, `AlgorithmName`, and `Options` (`cost` for Bcrypt; `memory_cost`, `time_cost`, and `threads` for Argon2).
Unrecognized strings return `HashInfo.Unknown` with `Algorithm = null`, `AlgorithmName = "unknown"`, and empty options.
`VerifyConfiguration` returns `true` when the hash was produced by the currently configured default driver algorithm.

## Changing the algorithm

Keep the package of the old algorithm until no stored hash uses it.
`Check` of the manager uses only the default driver, so check old hashes with the driver that made them:

```csharp
var driver = hashManager.VerifyConfiguration(hash) ? hashManager.Driver() : hashManager.Driver("bcrypt");
if (driver.Check("plain-text-password", hash) && hashManager.NeedsRehash(hash))
{
    hash = hashManager.Make("plain-text-password");
}
```

`NeedsRehash` returns `true` for every hash of another algorithm.
Without the old package, its hashes never pass `Check`, `Info` returns `HashInfo.Unknown`, and `IsHashed` returns `false`.
Never write `if (!IsHashed(x)) x = Make(x)` on stored values: it destroys every hash whose package is missing.

`JwtAuthGuard` checks passwords only with the default driver.
After a change of the algorithm, `AttemptAsync` returns `null` for every user with an old hash and logs a warning with the user ID.
To let these users in, check the old hash with its own driver as shown above, store the new hash, and then call `AttemptAsync`.
Without this step, they must reset their password.
A hash of the default algorithm with only another cost still works.

## Custom Drivers

A driver implements `IHasher`.
Its `Info` and `IsHashed` must recognize only its own hashes.
Register it as a keyed `IHasher` service, or at runtime using `Extend`:

```csharp
hashManager.Extend("custom", new CustomHasher());
var customHash = hashManager.Driver("custom").Make("secret");
```

> Breaking change: `BcryptHasher` moved to `Larasharp.Hashing.Bcrypt`, and `Argon2IHasher` and `Argon2IdHasher` moved to `Larasharp.Hashing.Argon2`.
> The format of the hashes did not change.
> The constructor `HashManager(HashingOptions?)` is gone: pass the name of the default driver and the drivers, or a service provider.
> Hashers are no longer services under their own type: use `IHashManager.Driver(name)` or the keyed `IHasher` service.
> Driver names are case-sensitive.
> `Info` and `IsHashed` of one driver recognize only the hashes of that driver.
> `ARGON_MEMORY`, `ARGON_TIME`, and `ARGON_THREADS` have upper limits, which also apply to stored hashes.

## Telemetry

`Larasharp.Hashing` emits standard `System.Diagnostics` spans and metrics under the `Larasharp.Hashing` source and meter:
- Spans: `hash.make`, `hash.check`, and `hash.needs_rehash` with tags `hashing.operation` and `hashing.driver`.
- Metrics: `hashing.operations` and `hashing.duration` (ms) with tags `hashing.operation` and `hashing.driver`.
Passwords and encoded hashes are never attached to spans, metrics, or error tags.
