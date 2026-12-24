# OAuth authorization server

`Larasharp.OAuth` turns an application into an OAuth 2.1 authorization server.
Other applications, command-line tools and MCP clients can then act for your users without seeing their passwords.
The package is optional.
An application without it has no OAuth code, routes or tables.

## Install

Add the `Larasharp.OAuth` package to the application project, and register its provider in `bootstrap/Providers.cs` with the other framework providers:

```csharp
new OAuthServiceProvider(oauth =>
{
    oauth.ConsentUrl = new Uri("https://app.example.com/oauth/consent");
    oauth.Scope("orders:read", "Read your orders");
    oauth.Scope("orders:write", "Create and change your orders");
    oauth.Resource("https://api.example.com/api");
}),
```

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

`oauth:install` writes a migration for the driver of the default connection to `database/migrations`, and a new `OAUTH_PRIVATE_KEY` to `.env`.
The PostgreSQL migration needs the history functions from the migrations that ship with a new application, so keep those migrations.
The HTTP server does not start without a signing key.

## Configuration

- `OAUTH_ISSUER`: the public URL of the authorization server, without a trailing slash.
  It defaults to `APP_URL`.
- `OAUTH_CONSENT_URL`: the frontend page that asks for consent.
  `ConsentUrl` in code replaces it.
- `OAUTH_PRIVATE_KEY`: the key that signs access tokens.
- `OAUTH_PREVIOUS_KEYS`: comma-separated public keys that stay trusted after a rotation.

Configuration output masks both keys.
The issuer and the consent URL must use HTTPS, except on a loopback host during development.

Set the other choices in code:

- `AccessTokenLifetime` is 15 minutes, `RefreshTokenLifetime` 30 days, `CodeLifetime` 1 minute and `RequestLifetime` 10 minutes.
- `RequestsPerMinute` is 60 for each caller and applies to all OAuth endpoints.
- `UserGuard` names the guard that identifies the user on the consent page.
  It defaults to the default guard.
- `DefaultScopes` lists the scopes granted when a client requests none.
- `Path` is `/oauth`.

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

The `oauth` guard compares the request path with the registered resources and picks the longest match.
It rejects a token for any other resource, so a token for `/mcp` does not open `/api`.
A path outside every resource accepts no token.

```csharp
oauth.Resource("https://api.example.com/api");
oauth.Resource(
    "https://api.example.com/mcp",
    metadataUrl: new Uri("https://api.example.com/.well-known/oauth-protected-resource/mcp"));
oauth.ExternalResource("https://reports.example.com");
```

`metadataUrl` adds `resource_metadata` to the challenges of `[Scope]`, which MCP clients need for discovery.
This package does not serve that protected resource document.
The MCP server or the API owns it.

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
Only the port of a loopback IP redirect, such as `http://127.0.0.1/callback`, can differ.
Every client must use PKCE with `S256`.

`oauth:clients` lists the clients.
`oauth:revoke <client>` revokes a client with all its tokens and consents.
Inject `IOAuthClients` to do the same in code.

### Clients that register themselves

MCP clients often have no earlier relationship with the server.
They can use the HTTPS URL of a client metadata document as their client ID, and this is on by default.
The server downloads the document over HTTPS from public addresses only.
It checks the address when it connects, follows no redirects and limits the size, the time and the cache.
Set `AllowClientHost` to accept only the hosts you trust, or set `ClientIdMetadataDocuments` to false to turn the feature off:

```csharp
oauth.AllowClientHost = host => host == "client.example.com";
oauth.SelfRegisteredScopes = ["orders:read"];
```

Set `DynamicClientRegistration` to true only for clients that cannot use metadata documents.
It opens a registration endpoint to everyone.
`SelfRegisteredScopes` limits the scopes of both kinds of clients.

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

Rotate the signing key without signing anyone out:

```sh
dotnet run --project app -- oauth:keys --rotate
```

The command moves the public half of the old key to `OAUTH_PREVIOUS_KEYS`.
Restart every server, and remove the old key after the longest access token lifetime.
With several servers, first add the new public key to `OAUTH_PREVIOUS_KEYS` everywhere, so no server meets an unknown key.
Use `oauth:keys --show` to print the values for a secret manager instead of writing `.env`.

Schedule `oauth:purge` every day.
It deletes expired requests, codes and tokens, and self-registered clients that nobody used for 30 days.

Rate limits and request logs need the real client address, so set `HttpOptions.ForwardedHeaders` when the server runs behind a proxy.
