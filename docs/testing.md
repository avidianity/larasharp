# Testing

`Larasharp.Testing` provides an isolated test application builder, an immutable HTTP feature-test client, fluent response assertions, execution-context assertions, and thread-safe fakes for every core framework subsystem.
The package has zero external NuGet dependencies beyond the Larasharp framework packages.

## TestApplication

`TestApplication` does not automatically register the packages your application uses.
For example, register the JWT and Argon2 providers in tests that use both.

```csharp
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Testing;

var builder = TestApplication.Create()
    .WithEnv("HASH_DRIVER", "argon2id")
    .ConfigureServices(services =>
    {
        new JwtAuthenticationServiceProvider().Register(services);
        new Argon2HashingServiceProvider().Register(services);
    });
```

Set `QUEUE_CONNECTION=sync` when the request must finish a job before the test checks its effects.
A `TestApplication` keeps rate limit counters in its own memory, so test applications never share them.
Test hosts that boot your real application share the counters for the same caller when they share a cache store, application name and environment.
Give those hosts separate cache stores for independent limits.

Use `TestApplication.Create()` to build an isolated test application without manual DI or host boilerplate.
Each built instance creates a dedicated temporary content root directory, writes an owner-only `.env` file with safe testing defaults, registers a frozen `Clock` as both `Clock` and `TimeProvider`, wires core framework providers (including encryption, hashing, and authentication, but no driver of a package such as [JWT](jwt.md#deterministic-testing)), and deletes the temporary directory on `Dispose` or `DisposeAsync`.

### DI-only tests

Call `Build()` for fast service-level tests that do not need an HTTP server.

```csharp
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Testing;

await using var app = TestApplication.Create()
    .WithEnv("APP_NAME", "Billing")
    .Freeze(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero))
    .FakeQueue()
    .FakeMail()
    .FakeHttp(http => http
        .PreventStrayRequests()
        .RespondJson(new { charged = true }))
    .ConfigureServices(services => services.AddScoped<BillingService>())
    .Build();

using var scope = app.Services.CreateScope();
var billing = scope.ServiceProvider.GetRequiredService<BillingService>();
await billing.ChargeAsync();

app.Http.AssertSentCount(1);
app.Queue.AssertPushed<SendReceiptJob>();
app.Context.AssertHas("billing.status", "charged");
```

### HTTP tests

Call `BuildHttpAsync()` to start an isolated loopback Kestrel host using `HttpKernel.UseHttpFramework` with `TestAuth` enabled automatically.
Use `AddControllers(params Type[])` or `AddControllers(params Assembly[])` to mount controllers, `MapRoutes(Action<IEndpointRouteBuilder>)` for minimal endpoints, `ConfigureMiddleware(Action<IApplicationBuilder>)` for custom middleware, and `ConfigureHttp(Action<HttpOptions>)` for HTTP options.

```csharp
await using var app = await TestApplication.Create()
    .AddControllers(typeof(InvoicesController))
    .MapRoutes(routes => routes.MapGet("/ping", () => Results.Ok(new { ok = true })))
    .FakeEvents()
    .BuildHttpAsync();

var response = await app.Client
    .ActingAs("user-42", roles: ["admin"])
    .GetJsonAsync("/v1/invoices");

response
    .AssertOk()
    .AssertJsonStructure("data.*.id");
```

Call `app.CreateClient()` whenever a test needs an additional clean `TestClient` instance bound to the same running server.

### Builder and application API

- `WithEnv(key, value)` overrides an environment value for `SettingsStore`, `IConfigRepository`, and `IConfiguration`.
- `Freeze(DateTimeOffset)` freezes the application clock at a specific UTC instant, and `Travel(TimeSpan)` shifts the clock forward or backward.
- `ConfigureServices(Action<IServiceCollection>)` registers application services before fakes are applied so enabled fakes always take precedence.
- `FakeQueue()`, `FakeMail()`, `FakeNotifications()`, `FakeEvents()`, `FakeBroadcast()`, `FakeCache()`, `FakeStorage()`, `FakeHttp()`, and `FakeProcess()` install the corresponding fakes in DI and expose them via typed properties on `TestApplication` (`Queue`, `Mail`, `Notifications`, `Events`, `Broadcast`, `Cache`, `Storage`, `Http`, `Process`).
- `Context` returns the registered `IContextRepository`, `Clock` returns the controllable clock, `Services` returns the root `IServiceProvider`, and `RootPath` returns the isolated temporary directory path.

## TestClient and TestResponse

`TestClient` is an immutable HTTP client that returns a `TestResponse` for fluent assertions.
Each helper returns a new `TestClient` instance without mutating the original client.

- Headers and negotiation: `WithHeader`, `WithHeaders`, `WithoutHeader`, `WithIdempotencyKey`, `Accept`, `AcceptJson`, `AcceptToon`, `WithQuery`.
- Host and tenant: `ForHost(hostname)` sends the requests to another hostname of the test server.
  `ForTenant(code)` sends them to the first hostname of a tenant of [Larasharp.Tenancy](tenancy.md#tests), or keeps a host that all tenants share.
- Authentication: `WithToken`, `WithBearerToken`, `WithoutBearerToken`, `WithBasicAuth`, `ActingAs(ClaimsPrincipal)`, `ActingAs(userId, roles, claims)`, and `AsGuest()`.
- Requests: `GetAsync`, `GetJsonAsync`, `PostJsonAsync`, `PutJsonAsync`, `PatchJsonAsync`, `DeleteJsonAsync`, `HeadAsync`, `PostMultipartAsync`, `SendAsync`, `SendJsonAsync`, `SendToonAsync`, plus `GetToonAsync`, `PostToonAsync`, `PutToonAsync`, and `PatchToonAsync` extensions.

`TestResponse` throws `TestAssertionException` with diagnostic details when an assertion fails.

- Status checks: `AssertStatus`, `AssertSuccessful`, `AssertOk`, `AssertCreated`, `AssertAccepted`, `AssertNoContent`, `AssertBadRequest`, `AssertUnauthorized`, `AssertForbidden`, `AssertNotFound`, `AssertConflict`, `AssertUnprocessable`, `AssertTooManyRequests`, `AssertServerError`, and `AssertRedirect`.
- Headers and body: `AssertHeader`, `AssertHeaderMissing`, `AssertContentType`, `AssertSee`, `AssertDontSee`.
- JSON and TOON readers: `Json<T>`, `JsonNode`, `JsonPath(path)`, `JsonPath<T>(path)`, `Toon<T>`, `ToonNode`, `ToonPath(path)`, `ToonPath<T>(path)`, and `Data<T>`.
- JSON and TOON assertions: `AssertJson`, `AssertJsonPath`, `AssertJsonMissingPath`, `AssertJsonCount`, `AssertJsonStructure`, `AssertJsonValidationErrors`, `AssertJsonValidationErrorFor`, `AssertOnlyJsonValidationErrors`, `AssertJsonMissingValidationErrors`, and matching `AssertToon*` methods.

## Framework fakes

Every fake can be used standalone, registered directly in an `IServiceCollection` via its static `Register(...)` method, or enabled through `TestApplication.Create()`.

### FakeHttpClient

`FakeHttpClient` intercepts outbound calls made through `IHttpClient` and records every sent request as a `RecordedHttpRequest`.

- Stubbing: `Respond(urlPattern, response)` with `*` wildcards, `Respond(handler)`, `RespondJson`, `RespondToon`, `RespondText`, `RespondSequence`, and `Throw`.
- Stray request protection: call `PreventStrayRequests()` to throw an `InvalidOperationException` showing the HTTP method and URL for any unmatched outbound request instead of returning a silent `200 OK`.
- Selective stray allowance: call `AllowStrayRequests(params string[] urlPatterns)` to allow specific unmatched URL patterns while blocking all others, or pass no patterns to re-enable all unmatched requests.
- Assertions: `AssertSent`, `AssertNotSent`, `AssertSentCount`, `AssertNothingSent`, and `AssertSentInOrder(params Func<RecordedHttpRequest, bool>[])`.

```csharp
var http = new FakeHttpClient()
    .PreventStrayRequests()
    .AllowStrayRequests("https://telemetry.internal/*")
    .RespondJson(new { id = 1 });
```

### QueueFake

`QueueFake` wraps registered queue connections and replaces batch storage in DI.
Jobs excluded from recording go to the configured driver.
A standalone fake needs an inner driver to forward jobs.
Use `Only(params Type[])` and `Except(params Type[])` for selective faking, `AvailableAt(Guid)` to inspect delayed dispatches, and `AssertPushed`, `AssertPushedOn`, `AssertPushedTimes`, `AssertNotPushed`, `AssertNothingPushed`, `AssertPushedWithChain`, `AssertPushedWithoutChain`, and `AssertBatched` for assertions.

### MailFake

`MailFake` implements `IMailTransport` and `IMailManager` and records both sent and queued messages across default and named mailers.
Use `Sent`, `Queued`, `SentVia`, `QueuedVia`, and assertions such as `AssertSent`, `AssertNotSent`, `AssertSentTo`, `AssertNotSentTo`, `AssertSentVia`, `AssertQueued`, and `AssertNothingQueued`.

### NotificationFake

`NotificationFake` captures rendered notification deliveries without dispatching over email or SMS transports.
Use `Sent`, `SentOf<T>`, `SentTo<T>`, `AssertSentTo<T>`, `AssertNotSentTo<T>`, `AssertNotSent<T>`, `AssertSentTimes<T>`, `AssertCount`, `AssertNothingSentTo`, `AssertSentOnDemand<T>`, and `AssertSentOnDemandTimes<T>`.

### EventFake

`EventFake` replaces `IEventDispatcher` in DI and supports selective faking with `Only`, `Except`, `FakeForAsync`, `WithoutFakingAsync`, and `Reset`.
Use `AssertDispatched<T>`, `AssertDispatchedTimes<T>`, `AssertDispatchedCount`, `AssertNotDispatched<T>`, and `AssertNothingDispatched`.

### HashFake

`TestApplication` hashes passwords with `HashFake`, which is fast and needs no hashing package.
Its hashes are easy to break, so it is only for tests, and `HASH_DRIVER` does not accept it.
To test with a real driver, call `WithEnv("HASH_DRIVER", "bcrypt")` and register the provider of its package with `ConfigureServices`.

### BroadcastFake

`BroadcastFake` implements `IBroadcaster` and `IBroadcastDriver` in memory.
Use `Recorded`, `SentOf<T>`, `SentNamed`, and broadcast assertions to verify channel names, event names, plain payloads (`PlainPayload`), and socket exclusions.

### CacheFake

`CacheFake` runs against an in-memory `ArrayCache` while keeping full operation history even after keys expire or are forgotten.
Use `Scoped(segment)` for scoped assertions and `AssertPut`, `AssertPutTimes`, `AssertNotPut`, `AssertNothingPut`, `AssertAdded`, `AssertNotAdded`, `AssertForgotten`, `AssertNotForgotten`, `AssertIncremented`, `AssertLocked`, `AssertLockReleased`, and `AssertCleared`.

### FilesystemFake

`FilesystemFake` stores files in memory and checks current state, bytes, UTF-8 text, visibility, and directories.
Use `AssertExistsAsync`, `AssertMissingAsync`, `AssertVisibilityAsync`, `AssertDirectoryEmpty`, `AssertEmpty`, and `AssertCount`.

### ProcessFake

`ProcessFake` replaces `IProcessRunner` and `IProcessFactory` in DI with wildcard command matching via `Fake`, `FakeSequence`, and `PreventStrayProcesses`.
Use `AssertRan`, `AssertRanTimes`, `AssertNotRan`, and `AssertNothingRan` to verify invoked processes.

## MCP servers

`Larasharp.Mcp` ships its own in-process test client, which the [MCP guide](mcp.md#testing) describes.

## Tenant leaks

`TenantLeak.AssertNoneAsync(client, "acme", "globex", action)` runs an action in two tenants of [`Larasharp.Tenancy`](tenancy.md#finding-leaks).
It throws `TestAssertionException` when data of one tenant reaches the other, and the message names the store, the key or table, and both tenants.
It also throws when the action proves nothing about a tenant, for example because it sent no request to that tenant.
It needs `CacheFake`, `FilesystemFake`, `QueueFake` and `BroadcastFake`.

## Context assertions

`ContextAssertions` adds fluent extension methods on `IContextRepository` that throw `TestAssertionException` on mismatch.

- Visible assertions: `AssertHas(key)`, `AssertHas(key, expectedValue)`, `AssertMissing(key)`, and `AssertExact(IDictionary<string, object?>)`.
- Hidden assertions: `AssertHasHidden(key)`, `AssertHasHidden(key, expectedValue)`, and `AssertMissingHidden(key)`.
- Empty assertion: `AssertEmpty()` verifies that both visible and hidden context contain no entries.
- Hidden values are always redacted in failure messages so sensitive metadata never leaks into test logs.

```csharp
app.Context
    .Add("tenant_id", "acme")
    .AddHidden("api_secret", "top-secret");

app.Context
    .AssertHas("tenant_id", "acme")
    .AssertMissing("other")
    .AssertHasHidden("api_secret", "top-secret")
    .AssertMissingHidden("unused");
```

## Test runner, impact analysis, and sharding

`Larasharp.Testing.Runner` adds pure-.NET Test Impact Analysis (TIA) and deterministic time-balanced sharding to xUnit v3 on Microsoft.Testing.Platform with zero Python dependencies.
Applications created with `larasharp new` include it automatically in `Directory.Packages.props`, the test `.csproj`, `.gitignore` (`.larasharp/`), and an MTP-enabled `global.json`.

### Opting in for existing applications

Existing applications need only one package reference in the test project and the Microsoft.Testing.Platform runner setting in `global.json`, with zero C# boilerplate.

```xml
<ItemGroup>
  <PackageReference Include="Larasharp.Testing.Runner" />
</ItemGroup>
```

```json
{
  "test": {
    "runner": "Microsoft.Testing.Platform"
  }
}
```

The package's `buildTransitive` props and targets automatically enable Microsoft.Testing.Platform, register the xUnit v3 `ImpactTestFramework`, and weave incremental method-entry hit-map probes into `Debug` test outputs.
Production `Release` and Native AOT builds are never woven.

### Local affected test execution

A normal test run (`dotnet run --project tests` or `dotnet test`) passively records a per-test dependency graph in `.larasharp/tia/tia.db`.
The dependency graph tracks executed C# source files, static constructors and `[ModuleInitializer]` closures, loopback Kestrel HTTP requests across controllers and middleware, named SQL queries, localization files, disk-asset reads, and a Roslyn static safety net for `const`, `enum`, `[Attribute]`, `partial`, `struct`, and `record` edits.

```bash
# Run the full suite and populate the local TIA index
dotnet run --project tests

# Run only tests affected by local changes and replay unchanged cached passes
dotnet run --project tests -- --affected
dotnet test -- --affected

# Diff against a specific Git ref instead of the last indexed commit
dotnet test -- --affected --tia-base origin/main

# Preview which tests would run or replay without executing them
dotnet test -- --affected --tia-explain

# Execute all selected tests live without replaying cached passes
dotnet test -- --affected --no-cache

# Reset the local TIA index and dependency graph
dotnet test -- --tia-reset
```

Previously failing tests always re-run until they pass.
Editing project files, lockfiles, configuration, migrations, seeders, source generators, or adding new controllers, middleware, service providers, hosted services, or route registrations triggers a safe full run.
Apply `[TiaAlwaysRun]` from `Larasharp.Framework.Testing.Runner` to any test method or class that must execute on every `--affected` run regardless of detected file changes.

```csharp
using Larasharp.Framework.Testing.Runner;
using Xunit;

public sealed class SmokeTests
{
    [Fact]
    [TiaAlwaysRun]
    public void CriticalBootCheckAlwaysRuns() => Assert.True(true);
}
```

### Auditing TIA accuracy with `--tia-verify`

Run `--tia-verify` to execute the entire test suite live with zero cached replay and compare the failures against TIA's predicted affected set.
If any test that TIA would have skipped fails, the command prints the missed test and changed file list and exits non-zero.

```bash
dotnet test -- --tia-verify
```

### Time-balanced sharding and timing manifests

Use `--shard k/n` to split a test suite deterministically across `N` workers using Longest Processing Time (LPT) bin packing with zero coordinator server.
By default (`--shard-granularity collection`), explicit `[Collection]` groups stay together on one shard while unannotated classes partition individually.
Pass `--shard-granularity class` to split mutex-only collections per class.

```bash
# Cold-start deterministic sharding (1-based index/count)
dotnet test --no-build -- --shard 1/4 --timings-out artifacts/timings-1.json

# Warm-start LPT sharding using a merged timing manifest
dotnet test --no-build -- --shard 1/4 \
  --timings-in .larasharp/test-timings.json \
  --timings-out artifacts/timings-1.json

# Merge per-shard observations with winsorized EMA (no tests run)
dotnet run --no-build --project tests -- --merge-timings \
  artifacts/timings-*.json --into .larasharp/test-timings.json
```

`--merge-timings` uses winsorized exponential moving averages (`--ema-alpha`, default `0.3`), ignores failed or partial-class observations so they never deflate full-class durations, and prunes deleted classes only when given a complete unpartial shard set.

### Composing `--affected` with `--shard k/n`

Combining `--affected` and `--shard k/n` filters to impacted tests first, scales partial-class LPT weights proportionally to selected test counts, and partitions only the impacted tests across shards.
Empty shards write valid empty `--timings-out` fragments and exit `0` automatically under `dotnet run --project tests`.
When invoking via `dotnet test` in .NET 11, pass `--ignore-exit-code 8` so the outer `dotnet test` host also exits `0` when an affected shard has zero tests.
When a `CI` environment variable is present, `--affected` requires `--tia-allow-ci` so CI workflows opt into selective PR runs explicitly.

### GitHub Actions workflow (zero Python)

```yaml
name: Tests

on:
  pull_request:
  push:
    branches: [main]

jobs:
  test:
    runs-on: ubuntu-latest
    strategy:
      fail-fast: false
      matrix:
        shard: [1, 2, 3, 4]
    steps:
      - uses: actions/checkout@v4
        with:
          fetch-depth: 0
      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: 11.0.x
      - name: Restore TIA index and timing manifest
        uses: actions/cache@v4
        with:
          path: .larasharp
          key: larasharp-test-meta-${{ github.ref_name }}-${{ github.sha }}
          restore-keys: |
            larasharp-test-meta-main-
      - name: Build tests
        run: dotnet build tests -c Debug
      - name: Run shard ${{ matrix.shard }}/4 (PR affected)
        if: github.event_name == 'pull_request'
        run: |
          dotnet test --project tests --no-build -c Debug -- \
            --affected --tia-allow-ci --tia-base origin/${{ github.base_ref }} \
            --shard ${{ matrix.shard }}/4 --ignore-exit-code 8 \
            --timings-in .larasharp/test-timings.json \
            --timings-out artifacts/timings-${{ matrix.shard }}.json
      - name: Run shard ${{ matrix.shard }}/4 (main full)
        if: github.event_name != 'pull_request'
        run: |
          dotnet test --project tests --no-build -c Debug -- \
            --shard ${{ matrix.shard }}/4 --no-cache --ignore-exit-code 8 \
            --timings-in .larasharp/test-timings.json \
            --timings-out artifacts/timings-${{ matrix.shard }}.json
      - uses: actions/upload-artifact@v4
        if: always()
        with:
          name: timings-${{ matrix.shard }}
          path: artifacts/timings-${{ matrix.shard }}.json

  merge-timings:
    if: github.event_name != 'pull_request' && success()
    needs: test
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: 11.0.x
      - uses: actions/download-artifact@v4
        with:
          pattern: timings-*
          path: artifacts
          merge-multiple: true
      - name: Build tests
        run: dotnet build tests -c Debug
      - name: Merge shard timings
        run: |
          dotnet run --no-build --project tests -- \
            --merge-timings artifacts \
            --into .larasharp/test-timings.json
      - name: Save updated timing manifest
        uses: actions/cache/save@v4
        with:
          path: .larasharp
          key: larasharp-test-meta-main-${{ github.sha }}
```
