# Support

`Larasharp.Support` provides core domain primitives and focused framework helpers without third-party dependencies.

## Clock

`Clock` subclasses `TimeProvider` and supports deterministic freezing and timer stepping.
Call `clock.Freeze()` or `clock.Freeze(instant)` to freeze time, or use `using var scope = clock.FreezeScope(instant)` to restore the prior state on disposal.
Use `clock.Advance(duration)` to step frozen time to each due timer's firing instant and execute callbacks in order.
Use `clock.Travel(offset)` to advance a frozen clock forward or jump the wall clock backward.
Inspect `clock.IsFrozen` and call `clock.Resume()` to return pending timers to real time.

## Identifiers, Money, and Secrets

`Ulid` is a 16-byte immutable value type for monotonic Crockford Base32 identifiers with `Timestamp` extraction, `ToGuid`/`FromGuid`, `ISpanParsable<Ulid>`, `ISpanFormattable`, `IUtf8SpanFormattable`, and an AOT-safe `System.Text.Json` converter for values and dictionary keys.
`Ulid` formats as 26 lowercase characters by default (pass `"U"` for uppercase), parses both cases, and sorts in the same ordinal order as its lowercase string.
ULIDs generated in the same millisecond are consecutive, so never use them as secrets or unguessable tokens.
`Timestamp` throws `ArgumentOutOfRangeException` for valid ULIDs whose 48-bit millisecond timestamp exceeds `DateTimeOffset.MaxValue`.
If a project also references the Cysharp `Ulid` package, add `using Ulid = Larasharp.Framework.Support.Ulid;` to disambiguate the type name.
Use `clock.NewUlid()` and `clock.NewUlidId<T>()` to generate ULIDs using the `Clock` time.
`UlidId<T>` wraps a `Ulid` with `Timestamp`, `IComparable<UlidId<T>>`, and `IParsable<UlidId<T>>` beside `EntityId<T>`.
`UlidId<T>`, `EntityId<T>`, and `LegacyId<T>` serialize and deserialize as their plain scalar values and dictionary keys in `System.Text.Json`.
`EntityId<T>` wraps a validated UUID v7 with `Timestamp` extraction, chronological ordering via `IComparable<EntityId<T>>`, and ASP.NET Core route/query binding via `IParsable<EntityId<T>>`.
`LegacyId<T>` wraps an integer identifier with `IComparable<LegacyId<T>>` and `IParsable<LegacyId<T>>`.
`Money` enforces three-letter uppercase currency codes and supports same-currency `+`, `-`, comparisons, unary `-`, `Abs`, `*`, `/`, and `Round`.
`Secret` redacts `ToString()` and debugger tooltips to `"***"`, blocks direct `System.Text.Json` serialization and deserialization, and compares values in constant time with `Equals` and `Matches`.

## String and Number Helpers

`Str` provides case conversions (`Slug`, `Snake`, `Kebab`, `Camel`, `Studly`, `Headline`), text helpers (`Squish`, `Limit`, `Words`, `Mask`, `Before`, `BeforeLast`, `After`, `AfterLast`, `Between`, `BetweenFirst`), predicates (`Is`, `IsUuid`, `IsUlid`, `IsJson`, `IsUrl`), and cryptographic generators (`Random`, `Password`, `Uuid`, `Uuid7`, `Ulid`).
`Str.Ulid()` returns lowercase 26-character ULIDs, while `Str.IsUlid` accepts both cases.
`Number` provides `Format`, `Percentage`, `Currency`, `FileSize`, `Abbreviate`, `ForHumans`, `Ordinal`, `Pairs`, and `ToDecimal`.
`Number.ToDecimal(19.99d)` returns `19.99`, while the cast `(decimal)19.99d` returns `19.989999999999998436805981328`.

## URLs, Timebox, and Lottery

`Url` wraps `Uri` with immutable fluent builders (`Url.Of`, `WithScheme`, `WithHost`, `WithPort`, `WithPath`, `WithQuery`, `WithQueryIfMissing`, `WithoutQuery`, `ReplaceQuery`, `WithFragment`, `ToUri`).
`Timebox` executes callbacks for at least a minimum duration using `TimeProvider` to mitigate timing side channels, padding thrown exceptions too unless `ReturnEarly()` is invoked.
`Lottery` models probabilistic sampling (`Lottery.Odds(chances, outOf)` or `Lottery.Odds(probability)`) with async-isolated deterministic overrides for tests (`AlwaysWin`, `AlwaysLose`, `ForceResultSequence`, `Fix`, `DetermineResultsNormally`).
