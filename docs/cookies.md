# Cookies

`Larasharp.Http` provides a Laravel-style request-scoped cookie jar (`ICookieJar`), opt-in encryption middleware (`UseCookies`), and controller and `HttpContext` convenience helpers.
Cookies are encrypted and authenticated with the framework's `IEncrypter` (`APP_KEY` and `APP_PREVIOUS_KEYS`) and bound to their cookie name to prevent swap attacks.

## Configuration

Default cookie attributes are owned by `CookieDefaultsOptions` (`Larasharp.Framework.Http.Cookies`), loaded from environment variables, and configured in `config/CookiesConfig.cs` through `SettingsStore`.

```env
COOKIE_PATH=/
COOKIE_DOMAIN=
COOKIE_SECURE=
COOKIE_HTTP_ONLY=true
COOKIE_SAME_SITE=lax
```

Defaults are secure by default:

- `COOKIE_PATH`: defaults to `/`.
- `COOKIE_DOMAIN`: defaults to `null` (host-only cookie).
- `COOKIE_SECURE`: defaults to `true` outside `local` and `testing` environments, and `false` in `local` and `testing`.
- `COOKIE_HTTP_ONLY`: defaults to `true`.
- `COOKIE_SAME_SITE`: accepts `lax` (default), `strict`, `none`, or `unspecified`.

Setting `COOKIE_SAME_SITE=none` when `COOKIE_SECURE=false` fails fast at startup with `InvalidDataException`.
Inject `CookieDefaultsOptions` to read cookie defaults, or run `config:show cookies` to inspect the configured `COOKIE_*` variables.
These `COOKIE_*` defaults apply only to cookies created through `ICookieJar`; direct calls to `Response.Cookies.Append` use ASP.NET Core's `CookieOptions` defaults.

## Enabling cookie middleware

Cookie encryption and queued cookie flushing are opt-in via `UseCookies` in `bootstrap/Application.cs`:

```csharp
using Larasharp.Framework.Http.Middleware;

internal static void ConfigureMiddleware(IApplicationBuilder pipeline)
{
    pipeline.UseCookies(options =>
    {
        options.Except.Add("theme");
        options.Except.Add(".AspNetCore.Cookies*");
    });
    pipeline.UseLarasharpAuthentication();
}
```

Register `UseCookies` before `UseLarasharpAuthentication` so incoming encrypted cookies (including `JWT_COOKIE_NAME`) are decrypted before authentication guards inspect `HttpContext.Request.Cookies`.
Register `UseCookies` after `UseTenancy` when the application uses [`Larasharp.Tenancy`](tenancy.md), because each tenant has its own encrypted cookies.
On an address that [all tenants share](tenancy.md#cookies), the names in the browser also end with the ID of the tenant.
The server does not start with the other order.
When encryption is enabled (the default), `UseCookies` validates `IEncrypter` at startup and fails fast with `MissingAppKeyException` if `APP_KEY` is missing outside `local` and `testing` environments.
Calling `UseCookies` a second time with a configuration callback throws `InvalidOperationException` at startup; configure options on the first `UseCookies` call or through `CookieEncryptionOptions`.
Register `UseCookies` on the main pipeline before any `UseWhen` or `Map` branches; calling `UseCookies` with options inside an earlier branch is not detected as a conflict at startup and its options take precedence for requests that enter that branch.
Re-executing `UseCookies` on the same request (including through `UseStatusCodePagesWithReExecute` or `UseExceptionHandler`, even with `CreateScopeForErrors = true`) is idempotent: it does not double-decrypt incoming cookies, attaches the re-entered scope's `ICookieJar`, and flushes all queued cookies once when the response starts with the last cookie for a given name and path winning.

## Using the cookie jar

Queueing cookies with `ICookieJar`, `Controller`, or `HttpContext` requires `UseCookies` to be registered in the HTTP pipeline; calling `Queue`, `Expire`, `QueueCookie`, or `ForgetCookie` without `UseCookies` or after the response has started throws `InvalidOperationException`.
`HttpServiceProvider` registers `ICookieJar` as a scoped service so queued cookies are isolated to a single HTTP request and never leak between concurrent requests.

```csharp
using Larasharp.Framework.Http.Contracts;
using Microsoft.AspNetCore.Mvc;
using Controller = Larasharp.Framework.Http.Controllers.Controller;

[Route("v1/preferences")]
internal sealed class PreferencesController : Controller
{
    [HttpPost]
    public IActionResult Update()
    {
        var existing = Cookie("locale");
        QueueCookie("locale", "en-US", TimeSpan.FromHours(12));
        QueueCookie(Cookies.Forever("visitor_id", "v-42"));
        ForgetCookie("legacy_banner");
        return Ok(new { previous = existing });
    }
}
```

`ICookieJar` keys queued cookies on name and path, not domain.
`ICookieJar` supports:

- `Make(name, value, lifetime, path, domain, secure, httpOnly, sameSite)`: creates an immutable `HttpCookie` using configured defaults for omitted attributes.
- `Forever(name, value, ...)`: creates a cookie lasting 400 days.
- `Forget(name, path, domain)`: creates an expired deletion cookie matching the given path and domain.
- `Queue(cookie)` and `Queue(name, value, ...)`: queues a cookie to be flushed only when `Response.OnStarting` runs (so clearing headers before the response starts, such as in `UseExceptionHandler`, preserves queued cookies, and streaming responses receive them before the first chunk).
- `Expire(name, path, domain)`: queues an expiring cookie (`Queue(Forget(...))`).
- `Unqueue(name, path)`: removes a queued cookie by name, or by name and path.
- `HasQueued(name, path)`: checks whether a cookie is queued.
- `Queued(name, path)`: retrieves a queued cookie without removing it.
- `GetQueuedCookies()`: returns all queued cookies for the current request.

`HttpContext` extension methods mirror these helpers: `Cookie(name)`, `HasCookie(name)`, `Cookies()`, `QueueCookie(...)`, `AppendCookie(cookie)`, and `ForgetCookie(name, path, domain)`.
If an application registers a custom `ICookieJar`, the middleware of `UseCookies` flushes it in `OnStarting` and throws `InvalidOperationException` if cookies remain queued after the response has started, while `HttpContext` and `Controller` helpers enforce queue-time validation.
A custom `ICookieJar` called directly without `UseCookies` registered must enforce its own middleware-active check.

## Encryption, name binding, and exceptions

When `UseCookies` is active:

- Incoming cookies are decrypted before downstream middleware or controllers read `HttpContext.Request.Cookies`, and cookie lookup is case-sensitive (`StringComparer.Ordinal`).
- `Request.Headers.Cookie` and `AuthRequest.Headers` still hold the raw unparsed header values from the client.
- Each encrypted value carries an HMAC-SHA256 prefix derived from the cookie name and encryption key, so copying a valid ciphertext to another cookie name is rejected.
- Key rotation works automatically through `IEncrypter` (`APP_KEY` and `APP_PREVIOUS_KEYS`): new cookies encrypt with the primary key, while incoming cookies decrypt and verify against the primary key followed by previous keys.
- Any tampered, malformed, plaintext (when not excepted), wrong-key, or name-swapped incoming cookie is treated as absent; it never throws and never reaches application code as raw text.
- Ordinary foreign plaintext cookies (such as analytics cookies) are ignored without incrementing the `encryption.errors` metric.
- A custom `IEncrypter` implementation must throw `DecryptException` from `DecryptString` for invalid cookie values; any other exception propagates as a server error.
- Outgoing cookies queued in `ICookieJar` and cookies appended directly through ASP.NET Core's `Response.Cookies.Append` are encrypted automatically unless listed in `CookieEncryptionOptions.Except`.
- Writing the `Set-Cookie` response header directly (via `Response.Headers.Append("Set-Cookie", ...)`) bypasses cookie encryption.
- Deletion cookies (`Forget`, `Expire`, `Response.Cookies.Delete`) are written with an empty value and Unix-epoch expiration without encrypting an empty deletion marker.
- `Response.Cookies.Delete(key)` automatically sets `Secure = true` for `__Secure-` and `__Host-` names (and `Path = "/"` for `__Host-`), and keeps ASP.NET Core's own behavior of removing earlier same-name `Set-Cookie` headers (unlike `Forget` and `Expire`, which append an expired cookie per name and path).
- `CookieEncryptionOptions.Except` accepts exact cookie names and trailing `*` prefix patterns (such as `.AspNetCore.Cookies*`), and rejects a lone `*` with `ArgumentException` (set `Encrypt = false` to disable encryption for all cookies).
- When using ASP.NET Core's `AddCookie` authentication, add `.AspNetCore.Cookies*` (or your custom cookie name with a trailing `*`) to `Except` because those tickets are already encrypted and signed by Data Protection and may be split into chunked cookies near the 4096-byte limit.
- `larasharp_maintenance` (`MaintenanceModeMiddleware.BypassCookie`) is excepted by default so maintenance bypass cookies continue to work without extra configuration.
- `JWT_COOKIE_NAME` works with both encrypted cookies (default) and cookies added to `CookieEncryptionOptions.Except`.

## Validation and browser size limits

`HttpCookie` and the outgoing cookie middleware validate every cookie before sending:

- Cookie names must be valid RFC 6265 tokens with no whitespace, separators, or control characters.
- Cookie values must not contain ASCII control characters.
- Cookie paths and domains must use printable ASCII characters without `;` (and without whitespace for domains), and each attribute value must not exceed 1024 bytes.
- `__Secure-` cookies must set `Secure = true`, and `__Host-` cookies must set `Secure = true`, `Path = "/"`, and omit `Domain`.
- `SameSiteMode.None` requires `Secure = true`.
- Following RFC 6265bis, Larasharp enforces a 4096-byte limit on the combined cookie name and URL-encoded value (excluding attributes) at queue or append time rather than at `HttpCookie` creation time.
- The plaintext URL-encoded size check runs only when the cookie is excepted or encryption is disabled, so UTF-8 or JSON payloads that exceed 4096 bytes when URL-encoded still succeed when encrypted if their ciphertext fits.
- For encrypted cookies, the built-in `Encrypter` predicts the deterministic encrypted size at queue time, while custom `IEncrypter` implementations encrypt once and measure the actual encoded output.
- Because the built-in `Encrypter` adds the 65-byte name-binding prefix, JSON envelope, and Base64 encoding, its practical plaintext limit is roughly 2,100 to 2,180 UTF-8 bytes depending on cookie name length and cipher (2,167 bytes for a 16-byte name using the default `AES-256-GCM` cipher).

## Interaction with idempotency

`IdempotencyMiddleware` scopes unauthenticated idempotency keys using the caller's cookies.
Because encryption produces a fresh random nonce/IV on every write, hashing the raw `Cookie` header would cause a legitimate retry with a freshly re-encrypted cookie to miss the idempotency cache.
When `UseCookies` is active, `IdempotencyMiddleware` hashes the canonical sorted length-prefixed decrypted cookies instead of the raw `Cookie` header, so retries carrying the same decrypted cookie state match the original claim and replay cleanly.
Because invalid, tampered, and non-excepted plaintext cookies are dropped before downstream middleware runs, unauthenticated clients whose requests differ only in invalid cookies share the same idempotency scope.

Stored idempotency responses intentionally do not capture or replay `Set-Cookie` headers.
Replaying cached `Set-Cookie` headers from shared Redis or PostgreSQL storage would persist sensitive cookie values in the idempotency store and could overwrite a caller's newer cookies with stale values on retry.
The original execution receives its `Set-Cookie` headers as normal, while replayed responses (`Idempotent-Replayed: true`) omit `Set-Cookie`.

## Upgrading

`Larasharp.Framework.Http.Controllers.Controller` now defines `Cookies`, `Cookie`, `HasCookie`, `QueueCookie`, and `ForgetCookie`.
Existing application controllers that declare their own members with the same names and signatures will trigger `CS0108`, which fails compilation when `TreatWarningsAsErrors` is enabled.
Rename the controller member or add the `new` modifier if you intend to hide the base member.
