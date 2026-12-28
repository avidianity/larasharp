# Authentication

`Larasharp.Authentication` provides driver-agnostic authentication guards, user providers, token revocation, HTTP middleware, controller attributes, and an automatic authorization bridge.
The core package has zero JWT-specific dependencies and lets applications plug in any guard driver through `IAuthGuard`, `Extend`, or `ViaRequest`.
When registering a custom `IAuthGuard` for `AUTH_GUARD`, also register its name with `services.AddDriverName<IAuthGuard>("custom")`.
This lets startup validate the setting without constructing the guard or its dependencies.

## Configuration

Set `AUTH_GUARD` in `.env` to select the default guard driver (for example `jwt`, `null`, or a custom driver name).
When `AUTH_GUARD` is omitted, the JWT provider selects `jwt` if `JWT_SECRET`, `JWT_PRIVATE_KEY`, or `JWT_PUBLIC_KEY` is present.
Otherwise the default guard is `null`.
Read the effective guard from `IAuthManager.DefaultGuard`.
Startup and `about` check `AUTH_GUARD` against registered names without constructing guards.

## Guards and custom drivers

`IAuthManager` is registered as a scoped service so the active `User` principal never leaks across concurrent requests.
Resolve a guard with `auth.Guard()` or `auth.Guard("name")`.

Register custom guards at startup or inside a provider:

```csharp
auth.Extend("custom", new MyCustomGuard());

auth.ViaRequest("api-key", (request, services, cancellationToken) =>
{
    var key = request.GetHeader("X-Api-Key");
    if (key != expectedKey)
        return Task.FromResult<ClaimsPrincipal?>(null);

    return Task.FromResult<ClaimsPrincipal?>(PrincipalFactory.Create(new AuthUser("service-1"), "api-key"));
});
```

Built-in driver-agnostic guards in `Larasharp.Authentication`:

- `NullAuthGuard` (`null`): treats every request as unauthenticated.
- `RequestAuthGuard`: wraps any `ViaRequest` resolver delegate.

For RFC 7515 and RFC 7519 JWT support, install `Larasharp.Authentication.Jwt` (documented in [jwt.md](jwt.md)).
To let other applications and MCP clients act for your users, install `Larasharp.OAuth` (documented in [oauth.md](oauth.md)).
Tokens of both packages belong to the tenant of [`Larasharp.Tenancy`](tenancy.md#tokens) that issued them.

## HTTP middleware and attributes

Enable ambient authentication middleware in `bootstrap/Application.cs` inside `ConfigureMiddleware`:

```csharp
pipeline.UseLarasharpAuthentication();
```

With [`Larasharp.Tenancy`](tenancy.md#install), call `UseTenancy` first, or the server does not start.

The middleware preserves an already-authenticated `HttpContext.User` (such as identities populated by `TestAuth` and `TestClient.ActingAs`) and syncs it into `IAuthManager`.

Protect controllers or actions with attributes:

- `[Auth]`: requires authentication using the default guard or an already-authenticated principal, returning HTTP 401 with `WWW-Authenticate: Bearer` on failure.
- `[Auth("jwt")]` or `[Auth("jwt", "api-key")]`: evaluates the listed guards in order until one authenticates the request.
  The first listed guard that implements `IChallengingGuard` writes the `WWW-Authenticate` header of the 401 response.
- `[Guest]` or `[Guest("jwt")]`: allows only unauthenticated callers without mutating `IAuthManager` state or dispatching `Failed` events, rejecting authenticated callers with HTTP 403.

`AuthenticationException` is marked `[DontReport]` and implements `IHttpException`, so `ErrorRenderer` formats 401 JSON or TOON error payloads automatically without reporting expected unauthenticated probes as server errors.

MCP servers name their guards with `Guard(...)`, and an OAuth guard must supply the claims in the [MCP guide](mcp.md#oauth).

## Authorization bridge

`AuthenticationServiceProvider` registers a scoped `IAccessActorResolver` and transient `AccessActor` so `IGate` resolves the current actor dynamically on each evaluation, even when injected into a controller constructor before `[Auth]` runs.
When a caller is authenticated, `IGate` and `[Can(...)]` automatically receive `Actor(id)` extracted from `ClaimTypes.NameIdentifier`, `sub`, or `Identity.Name`.
Unauthenticated requests resolve `GuestActor.Instance`.

## Token revocation and events

`ITokenRevocationStore` is registered as scoped and defaults to `CacheTokenRevocationStore` when `CacheStore` is registered, storing prefixed `auth:revoked:{tokenId}` keys with the token's remaining TTL (including `Leeway`) across array, database or Redis cache backends.
When the cache cannot check or record a revocation, the request fails with HTTP 503 and a one-second `Retry-After` header.
When no cache store is registered, `AuthenticationServiceProvider` falls back to `NullTokenRevocationStore`.

When `IEventDispatcher` is registered, `AuthManager` dispatches `Authenticated`, `Login`, `Failed`, `Logout`, `TokenRefreshed`, and `TokenRevoked` events.
