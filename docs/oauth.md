# OAuth authorization server

`Larasharp.OAuth` turns an application into an OAuth 2.1 authorization server.
Other applications, command-line tools and MCP clients can then act for your users without seeing their passwords.
The package is optional.
An application without it has no OAuth code, routes or tables.

## Install

Add the `Larasharp.OAuth` package to the application project, and name your scopes and addresses in `bootstrap/Application.cs`:

```csharp
.WithConfig(settings => settings.Change<OAuthOptions>((oauth, _) =>
{
    oauth.ConsentUrl = new Uri("https://app.example.com/oauth/consent");
    oauth.Scope("orders:read", "Read your orders");
    oauth.Scope("orders:write", "Create and change your orders");
    oauth.Resource("https://api.example.com/api");
    return oauth;
}))
```

This provider takes the place of the one that the [installed package registers](architecture.md#installed-packages).

Map the endpoints in `routes/ApiRoutes.cs`:

```csharp
app.MapControllers();
app.MapOAuth();
```

Then create the tables and the signing key:

```sh
dotnet run --project app -- oauth:install
dotnet run --project app -- migrate
```

`oauth:install` writes a migration for the driver of the default connection to `database/migrations/<driver>`, and a new `OAUTH_PRIVATE_KEY` to `.env`.
`migrations:publish` also writes the migration, together with those of your other packages, but no key.
The PostgreSQL migration needs the history functions from the migrations that ship with a new application, so keep those migrations.
The HTTP server does not start without a signing key.

With [`Larasharp.Tenancy`](tenancy.md#oauth), each tenant is its own authorization server.
`oauth:install` then writes the migration to `database/tenant/migrations/<driver>`, and `tenant:migrate` runs it.
Users sign in on the hostname of their tenant, and the access tokens also work on an [address that all tenants share](tenancy.md#one-address-for-all-tenants).

## Configuration

`OAuthOptions` reads the environment before `settings.Change<OAuthOptions>` runs.
Use `config:show oauth` to inspect the variables with all signing keys hidden.
The HTTP server requires a signing key, but `oauth:keys` can create the first one before the key checks run.
If only the next or previous keys remain, restore the active key before rotating it.
Only clear the remaining keys if you intend to start a new set and invalidate existing tokens.
No step can repair or rotate an active key that is not valid, because its public half is lost.
Restore the right value, or clear all three variables and run `oauth:keys` to start a new set, which also invalidates existing tokens.

- `OAUTH_ISSUER`: the public URL of the authorization server, without a trailing slash.
  It defaults to `APP_URL`.
- `OAUTH_CONSENT_URL`: the frontend page that asks for consent.
  `ConsentUrl` in code replaces it.
- `OAUTH_PRIVATE_KEY`: the key that signs access tokens.
- `OAUTH_NEXT_KEY`: the key that signs after the next rotation step.
  Servers trust and publish it already.
- `OAUTH_PREVIOUS_KEYS`: comma-separated public keys that stay trusted after a rotation.

Configuration output masks these keys.
The issuer and the consent URL must use HTTPS, except on a loopback host during development.

Set the other choices in code:

- `AccessTokenLifetime` is 15 minutes, `RefreshTokenLifetime` 30 days, `CodeLifetime` 1 minute and `RequestLifetime` 10 minutes.
- `RequestsPerMinute` is 60 for each caller.
  It applies separately to metadata and keys, to authorization and consent, and to tokens and revocation.
- `IntrospectionsPerMinute` is 600 for each authenticated client.
  An address can send ten times as many, so several APIs can share it.
  Requests above the limit of one client do not count for its address, and failed authentication does.
- `RegistrationsPerMinute` is 5 for each caller.
- `UserGuard` names the guard that identifies the user on the consent page.
  It defaults to the default guard.
- `DefaultScopes` lists the scopes granted when a client requests none.
- `Path` is `/oauth`.

### Issuer with a path

An issuer such as `https://auth.example.com/tenant` works in two setups, and neither needs another option in this package:

- The request path keeps `/tenant`.
  The endpoints are also mapped below the issuer path, such as `/tenant/oauth/token`.
- A proxy removes `/tenant` and sends `X-Forwarded-Prefix: /tenant`.
  Include `ForwardedHeaders.XForwardedPrefix` in `HttpOptions.ForwardedHeaders`, so the application knows the public path.

The proxy must overwrite or remove the `X-Forwarded-Prefix` header of every incoming request.
Otherwise a client chooses the public path that the application sees.
The `oauth` guard and `[Scope]` accept only the issuer path as a prefix, and refuse every token when a request arrives with another one.

The issuer path and `Path` cannot contain an empty segment or a question mark, also not as `%3F`.

In both setups, clients read the metadata at `/.well-known/oauth-authorization-server/tenant`.
The proxy must send that path to the application unchanged.

## Protect an API

Put `[Scope]` on a controller or an action:

```csharp
[ApiController]
[Route("api/orders")]
[Scope("orders:read")]
public sealed class OrdersController : Controller
{
    [HttpGet]
    public IActionResult Index() => Ok(new { can_write = User.HasScope("orders:write") });

    [HttpPost]
    [Scope("orders:write")]
    public IActionResult Store() => NoContent();
}
```

`[Scope]` signs the caller in through the `oauth` guard, so it needs no `[Auth]` attribute.
A caller needs every scope from the controller and the action.
Use `[Auth("oauth")]` when any valid access token is enough.

A request without a valid token gets status 401, and a token without the scope gets status 403:

```http
WWW-Authenticate: Bearer scope="orders:read"
WWW-Authenticate: Bearer error="insufficient_scope", scope="orders:read orders:write", error_description="The access token does not have the required scope."
```

Check scopes in code with `User.HasScope("orders:read")`, and read the calling client with `User.OAuthClientId()`.
`HasScope` is false for a user who signed in through another guard.
A scope limits the client, not the user.
Keep checking what the user may do with [authorization](authorization.md) policies.

A client credentials token has no user.
Its principal has a `client_id` claim but no `sub` claim, so it is never mistaken for a user.

## Resources and audience

Each access token belongs to one resource, and its `aud` claim holds the identifier of that resource.
Clients choose the resource with the `resource` parameter.
The first registered resource is the default, and the issuer is the only resource when you register none.

The `oauth` guard compares the public request path with the registered resources and picks the longest match.
The public path includes a prefix that a proxy removed and forwarded.
It rejects a token for any other resource, so a token for `/mcp` does not open `/api`.
A path outside every resource accepts no token.

```csharp
oauth.Resource("https://api.example.com/api");
oauth.Resource(
    "https://api.example.com/mcp",
    metadataUrl: new Uri("https://api.example.com/.well-known/oauth-protected-resource/mcp"));
oauth.ExternalResource("https://reports.example.com");
```

`metadataUrl` adds `resource_metadata` to the challenges of `[Scope]` and `[Auth("oauth")]`, which MCP clients need for discovery.
This package does not serve that protected resource document.
The MCP server or the API owns it.
An MCP server from `Larasharp.Mcp` publishes it, and the [MCP guide](mcp.md#use-the-oauth-server-of-this-application) shows the complete setup.

`ExternalResource` issues tokens for an API that runs in another application.
That API validates the signature with the published keys, and checks `iss`, `aud`, `exp` and the `at+jwt` header type.
It can also call the introspection endpoint to notice revoked tokens at once.

## Clients

```sh
dotnet run --project app -- oauth:client "Partner site" --redirect=https://partner.example.com/callback --scope=orders:read
dotnet run --project app -- oauth:client "Desktop tool" --public --redirect=http://127.0.0.1/callback
dotnet run --project app -- oauth:client "Nightly sync" --credentials --scope=orders:read
```

- A confidential client gets a secret, which the command prints once.
  The database keeps only its hash.
- Use `--public` for browser, mobile and command-line applications, because they cannot keep a secret.
- Use `--credentials` for a client that acts for itself.
  It must list its scopes.
- Use `--first-party` for your own applications, so users are not asked for consent.

Redirect URIs must match exactly.
Only the port of a loopback redirect can differ, such as in `http://127.0.0.1/callback` or `http://localhost/callback`.
Prefer `127.0.0.1`, because another program can listen on a different address of `localhost`.
Every client must use PKCE with `S256`.

`oauth:clients` lists the clients.
`oauth:revoke <client>` revokes a client with all its tokens and consents.
Inject `IOAuthClients` to do the same in code.

### Clients that register themselves

MCP clients often have no earlier relationship with the server.
They can use the HTTPS URL of a client metadata document as their client ID, and this is on by default.
The server downloads the document over HTTPS from public addresses only.
It checks the address when it connects, follows no redirects and limits the size, the time and the cache.
A failed download counts as failed for 30 seconds, and one slow host does not delay the others.
One caller can use only a small part of the downloads from a host, so it cannot block the clients of other callers there.
Set `AllowClientHost` to accept only the hosts you trust, or set `ClientIdMetadataDocuments` to false to turn the feature off:

```csharp
oauth.AllowClientHost = host => host == "client.example.com";
oauth.SelfRegisteredScopes = ["orders:read"];
```

Set `DynamicClientRegistration` to true only for clients that cannot use metadata documents.
It opens a registration endpoint to everyone.
`SelfRegisteredScopes` limits the scopes of both kinds of clients.
While either kind is on, the metadata advertises only these scopes in `scopes_supported`.

## Login and consent page

Larasharp has no views, so your frontend shows the login and consent page.
The authorize endpoint validates the request, stores it and redirects the browser to the consent URL with an opaque ID:

```text
https://app.example.com/oauth/consent?request=<id>
```

The page signs the user in, and then reads the request:

```js
const base = 'https://api.example.com/oauth/requests/' + encodeURIComponent(id);
const headers = { Authorization: `Bearer ${session}`, 'Content-Type': 'application/json' };
const request = await (await fetch(base, { headers, credentials: 'include' })).json();
```

```json
{
  "client": {
    "id": "https://client.example.com/oauth/client.json",
    "name": "Example client",
    "host": "client.example.com",
    "redirect_host": "127.0.0.1",
    "is_loopback": true,
    "is_self_registered": true
  },
  "scopes": [{ "name": "orders:read", "description": "Read your orders" }],
  "resource": "https://api.example.com/mcp",
  "expires_at": "2026-01-02T03:14:05+00:00",
  "consent_required": true,
  "approval_token": "<token>"
}
```

Send the decision with the approval token, and then send the browser to the returned URL:

```js
const response = await fetch(`${base}/approve`, {
  method: 'POST', headers, credentials: 'include',
  body: JSON.stringify({ approval_token: request.approval_token }),
});
location.assign((await response.json()).redirect_to);
```

Post to `/deny` in the same way when the user declines.

Follow these rules on the page:

- Always show `redirect_host`, and `host` when it is present.
  A self-registered client chooses its own name, so the name alone proves nothing.
- Warn the user when `is_loopback` is true, because any program on the device can receive that redirect.
- Approve without asking only when `consent_required` is false.
- Forbid framing with `Content-Security-Policy: frame-ancestors 'none'`.

The pending request belongs to one browser through an encrypted `__Host-` cookie, and to the first user who reads it.
Another browser or another user gets `request_not_found`.
The decision also needs the approval token and, when the browser sends an `Origin` header, the origin of the consent page or the issuer.

The cookie is `SameSite=Lax`, so host the page on the same site as the issuer, such as `app.example.com` and `api.example.com`.
When the origins differ, allow the page origin with credentials through the CORS services and middleware of ASP.NET Core.

### Remembered consent

The server remembers a consent for each user, client, resource and scope.
It asks again when a client requests more, and always asks when the redirect does not use HTTPS.
Inject `IOAuthConsents` to show users their connected applications and to disconnect them:

```csharp
var connected = await consents.ListAsync(userId, cancellationToken);
await consents.RevokeAsync(userId, clientId, cancellationToken);
```

`RevokeAsync` also revokes the tokens that came from the consent.
Call `RevokeAllAsync` when a user account closes.

## Endpoints

- `GET /.well-known/oauth-authorization-server`: server metadata.
  An issuer path is added at the end.
- `GET /oauth/authorize`: starts the authorization code flow.
- `POST /oauth/token`: accepts the `authorization_code`, `refresh_token` and `client_credentials` grants.
- `POST /oauth/revoke`: revokes a token together with every token from the same authorization.
- `POST /oauth/introspect`: describes a token to an authenticated confidential client.
- `GET /oauth/jwks`: the public signing keys.
- `POST /oauth/register`: exists only while dynamic client registration is on.

There is no implicit, password or device grant.

## Tokens

Access tokens are signed JWTs with the header type `at+jwt`.
The `oauth` guard never accepts tokens of the `jwt` guard, and the `jwt` guard never accepts OAuth tokens.
The `oauth` guard checks the database on each request, so a revoked token stops working at once.

Codes and refresh tokens are random values, and the database keeps only their hashes.
Each refresh token works once and returns a new one.
Using a code or a refresh token twice revokes every token from that authorization, also when the two requests reach different servers.
Clients must therefore not send the same refresh token in parallel.

## Operations

Rotate the signing key of one server without signing anyone out:

```sh
dotnet run --project app -- oauth:keys --rotate
```

The command creates a key of the same kind and moves the public half of the old key to `OAUTH_PREVIOUS_KEYS`.
Only one command changes the keys at a time, and a second one waits up to 10 seconds.
The empty `.env.lock` file belongs to that lock and can stay.
Restart the server to use the new key.

With several servers, rotate in two steps, so no server meets an unknown key.
First create the next key:

```sh
dotnet run --project app -- oauth:keys --prepare
```

Give every server the same `OAUTH_NEXT_KEY`, and restart them all.
They publish the new public key and still sign with the old key.
Then wait 5 minutes, because other APIs can cache the published keys for that long.
After that, sign with the new key:

```sh
dotnet run --project app -- oauth:keys --activate
```

Give every server the new `OAUTH_PRIVATE_KEY` and `OAUTH_PREVIOUS_KEYS`, clear `OAUTH_NEXT_KEY`, and restart them again.

Add `--show` to any step to print the changed values for a secret manager instead of writing `.env`:

```sh
dotnet run --project app -- oauth:keys --prepare --show
dotnet run --project app -- oauth:keys --activate --show
```

The output contains private keys.
An empty value means that you clear the variable.
Remove the old public key from `OAUTH_PREVIOUS_KEYS` after the longest access token lifetime.

Schedule `oauth:purge` every day.
It deletes expired requests, codes and tokens, and self-registered clients that nobody used for 30 days, with their consents.
A sign-in or a token refresh counts as use, and a client with a pending request stays.

Rate limits and request logs need the real client address, so set `HttpOptions.ForwardedHeaders` when the server runs behind a proxy.
