# Signed URLs

`Larasharp.Http` provides HMAC-SHA256 signed URLs and expiring temporary URLs through `ISignedUrlGenerator`, the `[Signed]` action filter attribute, and `HttpRequest` extension methods.
Signed URLs prevent callers from tampering with paths, hosts, query parameters, or expiration timestamps without holding the server's signing key.

## Configuration

`HttpServiceProvider` registers `ISignedUrlGenerator` as a singleton backed by `SignedUrlOptions`.
By default, `SignedUrlGenerator` falls back to `ApplicationOptions.Encryption.Key` (`APP_KEY`) and `ApplicationOptions.Encryption.PreviousKeys` (`APP_PREVIOUS_KEYS`) when `SignedUrlOptions.Key` is null.
If neither `SignedUrlOptions.Key` nor `APP_KEY` is configured, signing or verifying throws `InvalidOperationException`.

You can override signing settings explicitly through `SignedUrlOptions`:

```csharp
using Larasharp.Framework.Http.Routing;
using Larasharp.Framework.Support;

services.Configure<SignedUrlOptions>(options =>
{
    options.Key = new Secret("base64:...");
    options.PreviousKeys = [new Secret("base64:...")];
    options.DefaultIgnoredQueryParameters = ["utm_source", "utm_medium"];
});
```

Keys may be formatted as `base64:...`, raw Base64, hexadecimal, or UTF-8 secret material with at least 16 bytes (32 bytes recommended).
During key rotation, move the retiring key to `PreviousKeys` (or `APP_PREVIOUS_KEYS`).
New URLs always sign with the primary key, while verification checks the primary key followed by each previous key in constant time using `CryptographicOperations.FixedTimeEquals`.

## Generating Signed URLs

Inject `ISignedUrlGenerator` to create permanent or expiring signed links from `string`, `Uri`, or `Url` values:

```csharp
using Larasharp.Framework.Http.Contracts;

public sealed class InvitationLinks(ISignedUrlGenerator signer)
{
    public string Permanent(string invitationUrl) =>
        signer.Sign(invitationUrl);

    public string Expiring(string invitationUrl) =>
        signer.TemporarySign(invitationUrl, TimeSpan.FromMinutes(30));

    public string Relative(string path) =>
        signer.Sign(path, absolute: false);
}
```

`TemporarySign` accepts either a `DateTimeOffset` expiration timestamp or a `TimeSpan` lifetime computed from the registered `TimeProvider` (`Clock`).
Input URLs must not already contain the reserved `signature` or `expires` query parameters; passing either throws `ArgumentException`.
URL fragments (`#section`) are excluded from the HMAC calculation and preserved on the returned link.

## Relative Signed URLs

Pass `absolute: false` to omit scheme, host, and port from the canonical string and output link.
Relative signed URLs remain valid across reverse proxies, load balancers, and domain migrations when verified with `absolute: false`, `HasValidRelativeSignature`, or `[Signed(Relative = true)]`.

## Protecting Endpoints

Apply `[Signed]` to a controller or action to enforce a valid signature before the action executes:

```csharp
using Larasharp.Framework.Http.Routing;
using Microsoft.AspNetCore.Mvc;
using Controller = Larasharp.Framework.Http.Controllers.Controller;

[Route("v1/invitations")]
internal sealed class InvitationsController : Controller
{
    [HttpGet("accept")]
    [Signed]
    public IActionResult Accept([FromQuery] string token) => Ok(new { token });

    [HttpGet("download")]
    [Signed(Relative = true)]
    public IActionResult Download([FromQuery] string file) => Ok(new { file });

    [HttpGet("unsubscribe")]
    [Signed(IgnoreQuery = ["utm_source", "utm_campaign"])]
    public IActionResult Unsubscribe([FromQuery] string user) => Ok(new { user });
}
```

When a signature is missing, tampered, or expired, `[Signed]` throws `InvalidSignatureException`.
`InvalidSignatureException` implements `IHttpException` with HTTP status `403 Forbidden` and is marked `[DontReport]`, so `ErrorRenderer` returns the standard JSON or TOON 403 payload without emitting error reports.

## Manual Verification

Use the `HttpRequest` extension methods from `Larasharp.Framework.Http.Routing` when you need custom handling inside an action:

```csharp
if (!Request.HasValidSignature())
{
    throw new InvalidSignatureException();
}

var validRelative = Request.HasValidRelativeSignature();
var validTracked = Request.HasValidSignatureWhileIgnoring("utm_source", "fbclid");
var validRelativeTracked = Request.HasValidRelativeSignatureWhileIgnoring("utm_source");
```

Ignored query parameters are stripped before recomputing the HMAC.
The reserved `signature` and `expires` parameters are never ignored, even if listed in `IgnoreQuery` or `DefaultIgnoredQueryParameters`.

## Testing Expiration

`SignedUrlGenerator` reads the current UTC time from `TimeProvider`, which resolves to Larasharp's `Clock` in the application container.
Freeze and advance `Clock` in unit and feature tests to verify expiration boundaries deterministically:

```csharp
clock.Freeze(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
var url = signer.TemporarySign("https://example.com/reset?user=7", TimeSpan.FromMinutes(5));

clock.Advance(TimeSpan.FromMinutes(4));
Assert.True(signer.HasValidSignature(url));

clock.Advance(TimeSpan.FromMinutes(1));
Assert.False(signer.HasValidSignature(url));
```
