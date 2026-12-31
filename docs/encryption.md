# Encryption

`Larasharp.Encryption` provides authenticated symmetric encryption for strings, typed JSON values, and binary payloads with key rotation and zero external NuGet dependencies.
All cryptographic operations use the built-in .NET `System.Security.Cryptography` primitives.

## Configuration

Configure encryption in `.env` using `APP_KEY`, `APP_PREVIOUS_KEYS`, and `APP_CIPHER`:

```env
APP_KEY=base64:...
APP_PREVIOUS_KEYS=base64:...,base64:...
APP_CIPHER=AES-256-GCM
```

Supported ciphers:
- `AES-256-GCM` (default) - 32-byte key, 12-byte random nonce, 16-byte AEAD authentication tag.
- `AES-128-GCM` - 16-byte key, 12-byte random nonce, 16-byte AEAD authentication tag.
- `AES-256-CBC` - 32-byte key, 16-byte random IV, PKCS7 padding, and HMAC-SHA256 authentication.
- `AES-128-CBC` - 16-byte key, 16-byte random IV, PKCS7 padding, and HMAC-SHA256 authentication.

Keys may be formatted as `base64:...`, raw Base64, or hexadecimal matching the expected key length for `APP_CIPHER`.
`APP_KEY` and `APP_PREVIOUS_KEYS` are always masked as `***` in `SettingsStore.Display`, `ConfigRepository.Masked()`, and `config:show`.

In `local` and `testing` environments, omitting `APP_KEY` falls back to a random per-process key so local development and test suites run without extra setup.
In `staging` and `production` environments, resolving `IEncrypter` without `APP_KEY` throws `MissingAppKeyException`.

## Generating Keys

Use the `key:generate` console command to create and persist an application encryption key:

```sh
dotnet run --project app -- key:generate
```

Command options:
- `--show` - print the generated `base64:...` key to stdout without modifying `.env`.
- `--cipher=<name>` - override the cipher used for key generation (defaults to `APP_CIPHER` in `.env` or `AES-256-GCM`).
- `--force` - allow overwriting an existing non-empty `APP_KEY` when `APP_ENV=production`.

When writing to `.env`, `key:generate` preserves owner-only file permissions and never echoes the secret key to stdout.

## Encrypting and Decrypting

Inject `IEncrypter` via dependency injection or access `ServiceScope.Services.Crypt` inside a bound scope:

```csharp
using Larasharp.Framework.Encryption.Contracts;

public sealed class TokenStore(IEncrypter encrypter)
{
    public string ProtectToken(string rawToken) => encrypter.EncryptString(rawToken);

    public string RevealToken(string encryptedToken) => encrypter.DecryptString(encryptedToken);

    public string ProtectRecord(ApiCredentials credentials) => encrypter.Encrypt(credentials);

    public ApiCredentials RevealRecord(string payload) => encrypter.Decrypt<ApiCredentials>(payload);
}
```

`EncryptString` and `DecryptString` operate on raw UTF-8 string bytes.
`Encrypt<T>` and `Decrypt<T>` serialize values with `System.Text.Json` and never use unsafe binary serialization.
`EncryptBytes` and `DecryptBytes` encrypt and decrypt raw binary spans using the same authenticated envelope.

## Key Rotation

To rotate `APP_KEY` without invalidating existing encrypted payloads, move the previous key into the comma-separated `APP_PREVIOUS_KEYS` setting and generate a new `APP_KEY`.
New encryptions always use the primary key.
Decryption tries the primary key first and then each previous key in order, throwing `DecryptException` if none authenticate the payload.

Programmatically, call `Encrypter.WithPreviousKeys(keys)` to derive a new immutable encrypter with rotated decryption keys.
Call `GetAllKeys()` to inspect the primary key followed by all configured previous keys.

## Wire Format and Security

Encrypted payloads are Base64-encoded UTF-8 JSON envelopes with four string fields:

```json
{"iv":"<base64>","value":"<base64>","mac":"<lowercase-hex>","tag":"<base64>"}
```

For GCM ciphers, `iv` is a 12-byte random nonce, `tag` is the 16-byte authentication tag, and `mac` is empty.
For CBC ciphers, `iv` is a 16-byte random IV, `mac` is the lowercase hex `HMACSHA256(key, UTF8(iv + value))`, and `tag` is empty.
CBC ciphers intentionally reuse the encryption key for HMAC-SHA256 to remain wire-compatible with Laravel's encrypter; prefer the default `AES-256-GCM` AEAD cipher for new applications.
CBC decryption verifies the MAC in constant time using `CryptographicOperations.FixedTimeEquals` before attempting decryption to prevent padding oracle attacks.
Malformed envelopes, extra or missing fields, wrong lengths, wrong ciphers, and tampered ciphertext, IVs, tags, or MACs all throw `DecryptException`.

## Tenants

With [`Larasharp.Tenancy`](tenancy.md), each tenant has its own key, derived from `APP_KEY` and the tenant.
A value that one tenant encrypts cannot be decrypted by another tenant or without a tenant.
Use `RunCentralAsync` on both sides for a value that tenants share.

## Telemetry

`Larasharp.Encryption` emits standard `System.Diagnostics` spans and metrics under the `Larasharp.Encryption` source and meter:
- Spans: `encryption.encrypt` and `encryption.decrypt` with tags `encryption.operation` and `encryption.cipher`.
- Metrics: `encryption.operations` and `encryption.errors` tagged with `encryption.operation` and `encryption.cipher`.
- Plaintext, ciphertext, payloads, and encryption keys are never recorded in spans or metrics.
