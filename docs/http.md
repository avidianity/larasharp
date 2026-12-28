# HTTP framework

The host in `framework/Http` gives every application the same request pipeline, error shape, validation, list format, limits and contract checks.
A fresh application exposes zero routes.
The framework does not publish health, readiness, OpenAPI or file URLs.

## Controllers

Run `dotnet run --project app -- make:controller Demo ReadItem` and rebuild.
The generator writes a controller, request, validator, action and two HTTP tests.
The following example uses the generated request and action in a project named Cedar.

```csharp
using Cedar.App.Modules.Demo.Actions;
using Cedar.App.Modules.Demo.Http.Requests;
using Microsoft.AspNetCore.Mvc;
using Controller = Larasharp.Framework.Http.Controllers.Controller;

namespace Cedar.App.Modules.Demo.Http.Controllers;

[Route("demo/read-item")]
internal sealed class ReadItemController : Controller
{
    [HttpGet("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(StatusCodes.Status501NotImplemented)]
    public IResult Get([FromRoute] ReadItemRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ReadItemAction.Handle(request.Id, HttpContext.RequestAborted);
    }
}
```

The abstract base class applies `[ApiController]` without imposing a URL prefix.
It exposes `RequestId`, `ClientIp`, `BearerToken`, `Cookies`, `Cookie`, `HasCookie`, `QueueCookie`, `ForgetCookie`, `AbortIf` and `AbortUnless` helpers on top of `ControllerBase`.
The same request and cookie helpers (`RequestId()`, `ClientIp()`, `BearerToken()`, `ExpectsJson()`, `Cookie()`, `HasCookie()`, `Cookies()`, `QueueCookie()`, `AppendCookie()`, `ForgetCookie()`) are also available as `HttpContext` extension methods.
See [cookies.md](cookies.md) for request-scoped cookie queueing, encryption, key rotation, and `UseCookies` middleware.
Declare each route and HTTP verb explicitly.
Use constructor injection for services and `[FromBody]`, `[FromQuery]` or `[FromRoute]` for request models.
The application discovers concrete controllers in its assembly, including internal controllers.
`routes/ApiRoutes.cs` calls `MapControllers()` once.
A module can register services without defining any routes.
After adding or changing routes, run `dotnet run --project app -- contract:generate` before running the suite.
Replace the action's 501 placeholder and update its success test together.

## Pipeline

`Application.Create` registers the HTTP providers and builds the pipeline with `UseHttpFramework`.
Requests pass through these steps in order:

1. Optional `UseForwardedHeaders` runs first when `HttpOptions.ForwardedHeaders` is configured.
2. `RequestContext` gives the request a new UUID v7 ID and adds `X-Request-Id`, `X-Content-Type-Options: nosniff` and the version header to every response.
3. The exception handler and status code pages turn every failure into the standard error body.
4. `NegotiationMiddleware` negotiates `Accept` between JSON and TOON and transcodes JSON responses when the caller prefers TOON.
5. Routing selects the controller action.
6. `ThrottleMiddleware` applies the route's named limiter unless `[DisableThrottle]` is present.
7. `IdempotencyMiddleware` fingerprints opted-in requests and replays matching responses.
8. MVC binds action arguments (from JSON or TOON) and runs the registered validators.
9. The controller invokes its action and the middleware records the result.

Use `bootstrap/Application.cs` (`ConfigureMiddleware`) to register application middleware, including authentication and authorization, between routing and the limiter.

Startup runs `Preflight` before the server listens.
It rejects routes without a framework controller action, an attribute route and an explicit HTTP method.
It fails when a message key is missing, `HttpOptions` bounds are invalid, a route names an unknown limiter, a body has no validator, or a health check fails.
The error lists each failed check with its reason, and it carries the cause as its inner exception:

```text
Startup checks failed:
- database: The server refused the login (28P01). Check DB_USERNAME and DB_PASSWORD.
```

The reason is the description that the check returns, so never put an address, a login or a password in it.
When a check throws, or returns the message of its exception as the description, the error shows only the type of the exception.
Call `ReadinessCheck.ReadyAsync` from a controller to report dependency health (`ok`, `degraded`, or `failed`) if needed.
After startup, failed checks go through the application exception handler.
Repeated failures on the same route share the HTTP error reporting window.
The response contains dependency statuses without exception details.
`HttpOptions.ShutdownTimeout` sets how long shutdown waits for requests in flight.

## Errors

Code throws `HttpException`, and only `ErrorRenderer` writes error responses.
Use the factories: `BadRequest`, `Unauthenticated`, `Forbidden`, `NotFound`, `Conflict`, `Validation`, `TooManyRequests`, `BadGateway`, `ServiceUnavailable` and `GatewayTimeout`.
`BadRequest`, `Unauthenticated`, `Forbidden`, `NotFound` and `Conflict` accept an optional explicit user-facing message that overrides the default catalog text.
Any other exception becomes a 500, except client-aborted cancellations which record status 499 without writing a body.
`HEAD` error responses keep the error status and content type with an empty body.

```json
{
  "message": "The name field is required. (and 1 more error)",
  "code": "validation_failed",
  "request_id": "01a28fc5-cff4-79b7-adaa-72dc4f52da42",
  "errors": {
    "name": ["The name field is required."],
    "parts.0.sku": ["The sku field is required."]
  }
}
```

Unknown routes, wrong methods, oversized bodies and wrong content types use the same shape.
A 500 says `Server Error`; only the `Development` environment adds `exception`, `file`, `line` and `trace`.
Every 5xx is logged with route and request ID, and identical errors of one tenant are logged once per `ErrorReportWindow` (capped at 4096 tracked fingerprints per window).
401 and 403 responses increment the `http.server.denials` counter on the `Larasharp.Http` meter.

## Content negotiation and TOON

Responses default to `application/json; charset=utf-8` for `Accept: application/json`, `*/*`, or omitted `Accept` headers.
When a client or AI agent prefers `text/toon` or `application/toon` in `Accept`, controller results (`ObjectResult`, `IResult` and `TypedResults`) and `ErrorRenderer` responses serialize as `text/toon; charset=utf-8` with `Vary: Accept`.
Non-JSON responses such as binary file downloads and streams are never transcoded.
Requests carrying `Content-Type: text/toon` or `application/toon` decode through the same `snake_case`, strict-number, string-enum, `PatchField<T>` and unmapped-member rules as JSON.
Malformed TOON fails with 422 using the `validation.invalid_toon` message key.

## HTTP client

`HttpServiceProvider` registers `IHttpClient` backed by `IHttpClientFactory` for outbound HTTP calls.
Chain immutable request builders with `BaseUrl`, `WithHeader`, `WithHeaders`, `WithToken`, `WithBasicAuth`, `WithQuery`, `Accept`, `AcceptJson`, `AcceptToon`, `AsJson`, `AsToon`, `AsForm`, `WithBody`, `WithContent`, `Timeout`, `Retry` and `Throw`.
Send requests with `GetAsync`, `PostAsync`, `PutAsync`, `PatchAsync`, `DeleteAsync` or `SendAsync`.
`HttpClientResponse` exposes status flags (`Successful`, `Ok`, `Created`, `NoContent`, `Redirect`, `Failed`, `ClientError`, `ServerError`), `Header`, `Body`, `Bytes`, `Json<T>`, `JsonNode`, `Toon<T>`, `ToonNode`, `Data<T>` (auto-selecting TOON or JSON from `ContentType`) and `Throw`.
Retries honor `Retry-After` headers (capped at 60 seconds), rebuild request content on each attempt and support custom retry predicates.
In tests, call `FakeHttpClient.Register(services)` from `Larasharp.Testing` to stub URL patterns (`Respond`, `RespondJson`, `RespondToon`, `RespondText`, `RespondSequence`, `Throw`) and assert recorded traffic (`AssertSent`, `AssertNotSent`, `AssertSentCount`, `AssertNothingSent`).

## MessageCatalog

User-facing text lives in JSON files under `lang/en`, and code uses keys such as `http.not_found`.
`http.json` holds error and contract command messages, and `http-validation.json` holds validation messages.
A missing key stops startup, so English is the only language and there is no fallback text.

## Validation

See [validation.md](validation.md) for the full rule reference, `IRequestValidator`, `PatchField<T>`, and OpenAPI mapping.
The validation provider discovers one concrete FluentValidation validator per request type in the configured assemblies.
Typed JSON binding runs before field validation.
A conversion error can return 422 with only the binding failure, even when other fields violate rules.
For required collection elements, use `RuleForEach(x => x.Parts).NotNull().SetValidator(new PartValidator())`.
A child validator alone skips null elements.
Register nested validators too, because the contract reads bounds from registered validators only.
A controller action with an unvalidated complex request model fails at startup.

JSON uses snake_case names, strict numbers and enums as snake_case strings.
Unknown fields, wrong types and invalid dates fail with 422 and a field error keyed by JSON path.
The default body limit is 64 KiB through `HttpOptions.MaxRequestBodyBytes`.
Use `MaxItems` for collection caps, because FluentValidation ships no collection count rule.

## API conventions

Choose route prefixes and versioning in the application.
The generated controller has no version prefix.
List actions take `PageQuery` and return `Page<T>`, which writes records under `data` and paging facts under `meta`.

```json
{ "data": [], "meta": { "per_page": 50, "next_cursor": null, "prev_cursor": null } }
```

`per_page` defaults to 50 and is capped at 100.
Cursors are opaque, and a malformed cursor fails with 422.
Use non-null keys whose serialized envelope fits 384 UTF-8 bytes (512 base64url characters).
A plain ASCII string without escapes can contain 372 characters for forward pagination or 371 for backward pagination.
`PageQuery.Encode` rejects oversized keys before producing a link.
Build pages with `PageFactory.From` from rows fetched in key order, or `PageFactory.Of` for an in-memory sequence, and project rows with `Page<T>.Map`.
Pass a source-generated `JsonTypeInfo<TKey>` to `PageQuery.Encode`, `PageQuery.GetKey`, `PageFactory.From` or `PageFactory.Of` for AOT-safe composite cursor keys; built-in scalar keys (`int`, `long`, `decimal`, `string`, `Guid`, `DateTimeOffset`) encode without reflection automatically.
Use `PageQuery.Create` to build a cursor query outside HTTP requests.
For numbered pages with total counts, bind `OffsetPageQuery` (`page` and `per_page`) and return `OffsetPage<T>` built with `PageFactory.OffsetFrom` or `PageFactory.OffsetOf`.
For numbered pages without a total count query, return `SimplePage<T>` built with `PageFactory.SimpleFrom` or `PageFactory.SimpleOf`, and build navigation URLs with `Links(...)`.
See [pagination.md](pagination.md) for scalar cursor keys, descending slicing, `MapAsync`, and link windows.

A `PATCH` field of type `PatchField<T>` tells an absent field from `null`.
Write its rules against `.Value` with `.When(x => x.Field.IsSet)`; the contract still shows their bounds.

`[Idempotent]` opts a `POST` in to the `Idempotency-Key` header, and `[Idempotent(required: true)]` requires it.
Keys are scoped to the caller, method and route.
The retention period starts when the handler completes.
Applications with the same `APP_NAME` and `APP_ENV` share claims through their configured cache driver.
A SQLite cache file shares claims on one machine.
The array and null drivers use a separate in-memory HTTP store with a 64 MiB response body budget.
Shared keys contain hashes of caller and request identifiers, but cached response bodies can contain sensitive data.
Protect access to the cache accordingly.
Completed responses expire after `HttpOptions.IdempotencyLifetime` (24 hours by default).
Replays retain the status, body, content type, `Location` and `Retry-After`, including on errors.
They carry `Idempotent-Replayed: true` and a fresh request ID, and intentionally do not replay `Set-Cookie` headers.
When `UseCookies` is enabled, unauthenticated idempotency scoping hashes decrypted cookies rather than the raw `Cookie` header so retries with re-encrypted cookies replay cleanly.
Reusing the same key with different input returns 409.

Concurrent duplicates wait up to `HttpOptions.IdempotencyWait` (five seconds by default) before returning 503 with `Retry-After: 1`.
Timeout or cancellation of a duplicate leaves the owner free to finish.
Validation and authentication failures (401, 403, 415 and 422) release the key so corrected retries can proceed.
Empty responses such as 204 skip body writes on both capture and replay.
Replays of TOON framework errors rewrite `request_id` in the TOON payload just like JSON errors.
`Idempotency-Key` rejects blank values, control characters, duplicate headers and keys longer than 255 characters with 422.
Abandoned or unfinished claims expire after `HttpOptions.IdempotencyLifetime` so a crashed or interrupted owner does not wedge a key permanently while still guarding against blind immediate retries.
Only a graceful stop waits for the cache to release claims whose requests ended before taking ownership.
After requests finish, the host waits up to ten seconds or until its shutdown deadline, whichever comes first.
Disposing the host without stopping it cancels cleanup immediately.
The host logs how many uncertain claims retain their original lifetime if cleanup cannot finish.
After an owner failure, reconcile the operation against durable records before retrying.
Stop all old processes before starting any upgraded process.
Redis cannot find responses saved by the previous version, so retrying a request after the upgrade runs its action again.
Redis rate counters restart, and Redis lock keys change where the configured cache takes over from the previous lock store.
PostgreSQL claims and counters remain valid.

The claim namespace is `http:{environment}:{SHA256(app name)}:claim` and the key is `SHA256(scope)`, with uppercase hexadecimal hashes.
Redis stores one string per claim under `framework:{namespace length}:{namespace}:{key}`.
PostgreSQL stores the namespace and key in `framework.cache_entries`.
SQLite uses `cache_entries` in the separate cache file.
`cache:clear` leaves claims and request limits in place.
The scope joins the caller, method plus space plus raw route pattern, and key with newline characters.
Memory claims disappear on restart.
Use durable application constraints for effects that must survive lost claims.
Register custom `IThrottleStore` or `IIdempotencyClaimStore` services to replace the built-in stores.
A throttle store counts a request with `IncrementAsync` and takes one back with `DecrementAsync`.

## Rate limits

Every route counts against `api` unless its controller or action declares `[Throttle("name")]` or opts out with `[DisableThrottle]`.
`RateLimitOptions` (`Larasharp.Framework.Http`) reads `RATE_LIMIT_PER_MINUTE` for `api` (initially 60 in `.env.example`).
To customize only named limits, call `.WithHttp(HttpConfig.Configure)` on the application definition.
In `config/HttpConfig.cs`, use this callback without adding `WithConfig`.

```csharp
internal static void Configure(HttpOptions http, SettingsStore settings)
{
    http.RateLimits["sign-in"] = 5;
}
```

The framework defaults to 300 per minute without runtime configuration, 10 for `sign-in` and 30 for `uploads`.
Counts are per caller: the user ID (`NameIdentifier` or JWT `sub` claim) when signed in, otherwise the normalized client IP address (unmapping IPv4-mapped IPv6 addresses).
Responses carry `X-RateLimit-Limit` and `X-RateLimit-Remaining`.
A 429 response includes `Retry-After` in seconds and `X-RateLimit-Reset` as a Unix timestamp.
An attempt still counts if the cache records it but replies too late.
The selected cache driver shares one-minute windows under `http:{environment}:{SHA256(app name)}:limit`.
The array and null drivers use in-process counters that reset on restart.
Inject `RequestLimiter` and call `HitAsync` for a limit by another key, such as an API client that the endpoint authenticated.

## Contract

See [openapi.md](openapi.md) for the full OpenAPI 3.1 contract, validation schema mapping, bounds, and compatibility reference.
The command line can generate an offline document without enabling OpenAPI in the running HTTP host.
The application owns the settings in `config/OpenApiConfig.cs`.
The default document name is `api` and its version label is `current`.
Neither value modifies a URL or creates an HTTP route.

For example, a consumer can configure a named document and filter its contents.

```csharp
internal static OpenApiSettings Document { get; } = new("partners", "2027-04")
{
    Title = "Partner API",
    RegisterInHttpHost = true,
    Configure = options => options.ShouldInclude = description =>
        description.RelativePath?.StartsWith("partners/", StringComparison.Ordinal) == true,
};
```

`RegisterInHttpHost` defaults to false.
Set it to true to resolve the document in a controller.
Registering the services leaves publication, access control and the URL to the application.
The optional `Configure` callback receives ASP.NET Core's `OpenApiOptions` after framework defaults.
The default serialization format is OpenAPI 3.1.
Validator rules become `required`, `minLength`, `maxLength`, `minimum`, `maximum`, `pattern`, `format` and `maxItems`.
Conditional rules never mark a field required.

`contract/openapi.json` is the checked-in snapshot.
It has sorted keys, sorted `required` lists, LF line endings, no servers and no build version, so a build with the same routes writes the same bytes.
`TheSnapshotMatchesTheProductionRoutes` fails when the routes change without a new snapshot.

The checks are:

- `ContractBounds.Check` fails any query or body input without a bound: a string without `maxLength`, an array without `maxItems`, or a number without a lower and an upper bound.
- `ContractComparison.Compare` fails removals, renames, type and format changes, tighter inputs, newly required inputs and outputs that are no longer always returned.
  Additions pass.

The command line runs them through `ContractCommand.RunAsync`:

```text
contract:generate [file]
contract:check [--snapshot file] [--released file]
```

`contract:check` exits with 1 for a stale snapshot, an unbounded input, or a breaking change from the released file.

## Versions

`HttpOptions.BuildVersion` appears in the version header and the published contract.
The header name is `HttpOptions.VersionHeader`, which defaults to `Larasharp-Version`.
Call `PublishedContract.PublishAsync(HttpContext.RequestServices, HttpContext.RequestAborted)` and return the resulting JSON with the `application/json` content type.
The published copy includes `info.x-build-version`.

## Tests

`tests/Feature/Http` starts the real host on a loopback port and sends real HTTP requests.
`Larasharp.Testing` provides a Laravel-style HTTP feature-testing harness built around `TestClient`, `TestResponse` and opt-in `TestAuth`.
Start a client with `await app.StartTestClientAsync()` and chain immutable request builders: `ActingAs`, `AsGuest`, `WithToken`, `WithBasicAuth`, `WithHeader`, `WithHeaders`, `WithoutHeader`, `WithIdempotencyKey`, `WithQuery`, `AcceptJson`, `AcceptToon`, `GetJsonAsync`, `PostJsonAsync`, `PutJsonAsync`, `PatchJsonAsync`, `DeleteJsonAsync`, `GetToonAsync`, `PostToonAsync`, `PutToonAsync`, `PatchToonAsync`, `PostMultipartAsync` and `HeadAsync`.
Wire `TestAuth.Configure(services)` and `TestAuth.Use(app)` in test setup (done automatically by scaffolded `TestApi.Create`) to authenticate concurrent test clients independently via `ActingAs`.
Chain fluent assertions on `TestResponse`: `AssertOk`, `AssertCreated`, `AssertAccepted`, `AssertNoContent`, `AssertStatus`, `AssertSuccessful`, `AssertRedirect`, `AssertBadRequest`, `AssertUnauthorized`, `AssertForbidden`, `AssertNotFound`, `AssertConflict`, `AssertUnprocessable`, `AssertTooManyRequests`, `AssertServerError`, `AssertHeader`, `AssertHeaderMissing`, `AssertContentType`, `AssertSee`, `AssertDontSee`, `AssertJson`, `AssertExactJson`, `AssertJsonPath`, `AssertJsonMissingPath`, `AssertJsonCount`, `AssertJsonStructure`, `AssertJsonValidationErrors`, `AssertJsonValidationErrorFor`, `AssertOnlyJsonValidationErrors`, `AssertJsonMissingValidationErrors`, `AssertToon`, `AssertToonPath`, `AssertToonCount` and `AssertToonValidationErrors`.
The `/v1/test-*` routes and the `Widget` types exist only in the test project.
`ContractCases` generates a valid body plus missing, extra, oversized and wrong-type cases for each operation from the generated contract, and the tests expect 422 for every case.
`Fixtures/contract-base.json` is a separate document that proves which contract changes pass and which fail.
