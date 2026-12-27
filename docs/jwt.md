# JWT Authentication

`Larasharp.Authentication.Jwt` implements RFC 7515 (JWS) and RFC 7519 (JWT) directly on .NET `System.Security.Cryptography` with zero external NuGet dependencies.
It registers `IJwtTokenService` and the `jwt` guard driver (`JwtAuthGuard`) for `Larasharp.Authentication`.

## Supported algorithms

- HMAC: `HS256` (minimum 32-byte key), `HS384` (minimum 48-byte key), and `HS512` (minimum 64-byte key).
- RSA (PKCS#1 v1.5, minimum 2048-bit key): `RS256`, `RS384`, and `RS512`.
- ECDSA (IEEE P1363 fixed-width JWS format, strict NIST curve binding): `ES256` (P-256), `ES384` (P-384), and `ES512` (P-521).

Tokens carrying `alg: none`, mismatched algorithms, unsupported `crit` header extensions (RFC 7515 section 4.1.11), or duplicate JSON keys are always rejected.

## Configuration

`JwtOptions.Read` reads these environment variables through `Env`.
Register a `SettingsStore` before the JWT provider in a standalone host.
Startup checks the final key, algorithm and token lifetimes.

- `JWT_ALGORITHM`: signing algorithm (`HS256` by default).
- `JWT_SECRET`: symmetric signing key (supports `base64:...`, hex, or UTF-8).
- `JWT_PREVIOUS_SECRETS`: comma-separated previous symmetric keys accepted during zero-downtime key rotation.
- `JWT_PRIVATE_KEY`: PEM-encoded RSA or ECDSA private key for asymmetric signing.
- `JWT_PUBLIC_KEY`: PEM-encoded RSA or ECDSA public key (optional when `JWT_PRIVATE_KEY` is present, or used alone for verification-only services).
- `JWT_KEY_ID`: optional `kid` header claim emitted on signed tokens.
- `JWT_ISSUER`: expected `iss` claim when set.
- `JWT_AUDIENCE`: expected `aud` claim when set (matches single string or array `aud` claims).
- `JWT_TTL_MINUTES`: access token lifetime in minutes (default `60`).
- `JWT_REFRESH_TTL_MINUTES`: refresh token lifetime in minutes (default `20160`, 14 days).
- `JWT_LEEWAY_SECONDS`: clock skew tolerance in seconds for `exp` and `nbf` (default `0`).
- `JWT_COOKIE_NAME`: optional cookie name checked when the `Authorization: Bearer` header is absent.

`ConfigMasking` automatically redacts `JWT_SECRET`, `JWT_PREVIOUS_SECRETS`, and `JWT_PRIVATE_KEY` in configuration output.

Set `JwtOptions.HeaderType` in code to give one kind of token its own `typ` header.
The default is `JWT`, and a token with another `typ` header is rejected.
A token without a `typ` header is accepted only while the default is in use.

## Token issuance, refresh rotation, and revocation

`JwtAuthGuard` issues paired access (`typ: access`) and refresh (`typ: refresh`) tokens with unique `jti` identifiers.
Access validation rejects refresh tokens, and refresh validation rejects access tokens.

Calling `RefreshAsync` validates the refresh token, atomically claims and revokes the old refresh token `jti` via `ITokenRevocationStore.TryRevokeAsync` for `(exp + Leeway) - now` to prevent concurrent replay, reloads the user from `IAuthUserProvider` when registered, and issues a fresh access and refresh pair.

Calling `RevokeAsync` accepts either a raw JWT or a bare `jti` identifier and records it in `ITokenRevocationStore`.

## Tenants

With [`Larasharp.Tenancy`](tenancy.md#tokens), a token carries its tenant in the signed claim `larasharp:scope`, and is valid only there.
`IJwtTokenService` writes and checks the claim, so every guard that uses it follows the rule.
A claims factory or `IssueAsync` with extra claims cannot change it.
An application without that package issues tokens without the claim, and refuses tokens that have it.
In a [cell](cells.md#revoked-tokens), the signed claim `larasharp:revocations` follows the same rules.

## Deterministic testing

`JwtTokenService` reads time through `TimeProvider` (`Clock`), so `Clock.Freeze` and `Clock.Advance` test `exp`, `nbf`, and `Leeway` behavior deterministically.
`TestApplication` registers no driver package, so a test that issues or reads tokens adds the provider with `ConfigureServices(services => new JwtAuthenticationServiceProvider().Register(services))`.
In HTTP feature tests, attach bearer tokens with `client.WithBearerToken(token)` and clear them with `client.WithoutBearerToken()`.
