# Authorization

Larasharp provides authorization with `IGate`, `Gate`, keyed abilities, cohesive `ResourcePolicy<T>` classes, `[UsePolicy]`, guest handling, global hooks, and HTTP `[Can]` filters.

## Actors and guests

Authenticated callers are represented by `Actor` or `SystemActor`, both deriving from `AccessActor`.
`Actor` carries the authenticated `Roles` set and `Claims` dictionary populated from the request principal, so policies and abilities can check `actor.IsInRole("admin")` or `actor.FindClaim("email")` directly.
Unauthenticated callers evaluate as `GuestActor.Instance` (`actor.IsGuest == true`).
When no `AccessActor` is registered in the current request scope, `IGate` resolves with `GuestActor.Instance` instead of throwing.
By default, all abilities and policies deny guests before running.
Opt into guest access by overriding `AllowsGuests => true` on an ability or policy class, or passing `allowGuests: true` to a delegate registration helper.

## Abilities and policies

Register resource-less abilities with `services.AddGateAbility<TAbility>("export")` or `services.AddGateAbility("view-dashboard", handler)`.
Register single-action resource policies with `services.AddPolicy<TResource, TPolicy>("read")` or `services.AddAsyncPolicy<TResource, TPolicy>("delete")`.
Register cohesive multi-action policies by deriving from `ResourcePolicy<T>` and calling `services.AddResourcePolicy<TResource, TPolicy>()`.
`ResourcePolicy<T>` dispatches `viewAny`, `create`, `view`, `update`, `delete`, `restore`, and `forceDelete` (accepting camelCase, kebab-case, and snake_case), plus `AuthorizeCustomAsync` for custom abilities.
Override `BeforeAsync` on a `ResourcePolicy<T>` to short-circuit all checks on that policy for super-administrators or blocked accounts.
Attach `[UsePolicy(typeof(DocumentPolicy))]` to a resource type for automatic discovery when no `IResourcePolicy<T>` is explicitly registered.
All class-based abilities, policies, and hooks are registered as scoped services so they can safely inject scoped dependencies such as database connections.

## Evaluating the gate

Use `InspectAsync` to obtain the full `AuthorizationResponse` (including `Allowed`, `Denied`, `Message`, `Code`, and `Status`).
Use `AllowsAsync`, `DeniesAsync`, `AnyAsync`, `NoneAsync`, and `CheckAsync` (true when every listed ability is allowed) for boolean checks.
Use class-level generic overloads such as `gate.AllowsAsync<Document>("create")` or `gate.AuthorizeAsync<Document>("viewAny")` when no resource instance exists yet.
Use `AuthorizeAsync` to throw `AuthorizationException` on denial.
Use `ForActor(actor)` (or `ForActor(null)` for guests) to evaluate permissions for another caller.
Use `HasAbility(ability)` and `HasPolicy<T>(ability)` to inspect registered rules.

## Responses and default denial

Return `AuthorizationResponse.Allow()`, `Deny(message, code, status)`, `DenyWithStatus(status, message, code)`, or `DenyAsNotFound(message, code)`.
Configure the fallback denial response globally with `services.ConfigureAuthorization(o => o.DefaultDenialResponse = AuthorizationResponse.DenyAsNotFound())`.
`ErrorTranslation` maps `AuthorizationException` to HTTP 403, 404, or the custom 4xx/5xx status code carried by `AuthorizationResponse`.

## Inline checks and hooks

Use `AllowIf`, `AllowIfAsync`, `DenyIf`, and `DenyIfAsync` for one-off checks that throw `AuthorizationException` on failure.
Inline checks intentionally bypass global `IGateHook` before and after hooks.
Register global hooks with `AddGateHook<THook>()`, `AddGateBefore(...)`, or `AddGateAfter(...)`.
When an `IGrants` service is registered, grants must allow the ability before any ability handler or policy runs.

## HTTP controllers and `[Can]`

Decorate controllers or action methods with `[Can("view-reports")]` for resource-less abilities or `[Can("create", typeof(Document))]` for class-level policy checks.
Inside controllers deriving from `Larasharp.Framework.Http.Controllers.Controller`, use `Gate` or call `await AuthorizeAsync(...)` directly.
