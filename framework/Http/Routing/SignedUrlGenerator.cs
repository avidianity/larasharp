using Larasharp.Framework.Encryption;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Support;
using Microsoft.Extensions.Options;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Http.Routing;

/// <summary>Default HMAC-SHA256 implementation of <see cref="ISignedUrlGenerator"/> supporting expiring links and key rotation.</summary>
[SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "Implements ISignedUrlGenerator string URL overloads alongside Uri and Url overloads.")]
[SuppressMessage("Design", "CA1055:URI-like return values should not be strings", Justification = "Implements ISignedUrlGenerator returning formatted URL strings.")]
public sealed class SignedUrlGenerator : ISignedUrlGenerator
{
    private readonly IOptions<SignedUrlOptions> options;
    private readonly TimeProvider timeProvider;
    private readonly SettingsStore? applicationOptions;
    private readonly IIsolationScope? isolationScope;

    public SignedUrlGenerator(
        IOptions<SignedUrlOptions> options,
        TimeProvider? timeProvider = null,
        SettingsStore? applicationOptions = null,
        IIsolationScope? isolationScope = null)
    {
        this.options = options ?? throw new ArgumentNullException(nameof(options));
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.applicationOptions = applicationOptions;
        this.isolationScope = isolationScope;
    }

    public SignedUrlGenerator(
        SignedUrlOptions options,
        TimeProvider? timeProvider = null,
        SettingsStore? applicationOptions = null,
        IIsolationScope? isolationScope = null)
        : this(Options.Create(options ?? throw new ArgumentNullException(nameof(options))), timeProvider, applicationOptions, isolationScope)
    {
    }

    /// <inheritdoc />
    public string Sign(string url, bool absolute = true) => SignCore(url, expiresAt: null, absolute);

    /// <inheritdoc />
    public string Sign(Uri uri, bool absolute = true) => SignCore(FormatUri(uri), expiresAt: null, absolute);

    /// <inheritdoc />
    public string Sign(Url url, bool absolute = true)
    {
        ArgumentNullException.ThrowIfNull(url);
        return SignCore(url.ToString(), expiresAt: null, absolute);
    }

    /// <inheritdoc />
    public string TemporarySign(string url, DateTimeOffset expiresAt, bool absolute = true) =>
        SignCore(url, expiresAt, absolute);

    /// <inheritdoc />
    public string TemporarySign(string url, TimeSpan lifetime, bool absolute = true) =>
        SignCore(url, timeProvider.GetUtcNow().Add(lifetime), absolute);

    /// <inheritdoc />
    public bool HasValidSignature(string url, bool absolute = true, IEnumerable<string>? ignoreQuery = null)
    {
        ArgumentNullException.ThrowIfNull(url);
        return VerifyCore(url, absolute, ignoreQuery);
    }

    /// <inheritdoc />
    public bool HasValidSignature(HttpRequest request, bool absolute = true, IEnumerable<string>? ignoreQuery = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (absolute && (!request.Host.HasValue || string.IsNullOrWhiteSpace(request.Scheme)))
            return VerifyCore(string.Empty, absolute: true, ignoreQuery);

        var url = absolute
            ? $"{request.Scheme}://{request.Host.ToUriComponent()}{request.PathBase.ToUriComponent()}{request.Path.ToUriComponent()}{request.QueryString.Value}"
            : $"{request.PathBase.ToUriComponent()}{request.Path.ToUriComponent()}{request.QueryString.Value}";
        return VerifyCore(url, absolute, ignoreQuery);
    }

    /// <inheritdoc />
    public bool HasValidRelativeSignature(HttpRequest request, IEnumerable<string>? ignoreQuery = null) =>
        HasValidSignature(request, absolute: false, ignoreQuery);

    private string SignCore(string url, DateTimeOffset? expiresAt, bool absolute)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        if (!SignedUrlCodec.TryParseTarget(url, absolute, out var prefix, out var rawQuery, out var fragment))
        {
            throw new ArgumentException(
                absolute ? "An absolute URL with scheme and host is required." : "A valid URL is required.",
                nameof(url));
        }

        if (!SignedUrlCodec.TryParseQuerySegments(rawQuery, out var segments))
            throw new ArgumentException("A valid URL is required.", nameof(url));
        EnsureNoReservedParameters(segments, nameof(url));

        var queryParts = new List<string>(segments.Count + 2);
        foreach (var segment in segments)
            queryParts.Add(segment.RawSegment);

        if (expiresAt is { } expiry)
            queryParts.Add($"{SignedUrlCodec.ExpiresParameter}={expiry.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}");

        var canonicalUrl = SignedUrlCodec.FormatUrl(prefix, queryParts, fragment: null);
        var signature = ComputeSignatureHex(canonicalUrl);
        queryParts.Add($"{SignedUrlCodec.SignatureParameter}={signature}");
        return SignedUrlCodec.FormatUrl(prefix, queryParts, fragment);
    }

    private bool VerifyCore(string url, bool absolute, IEnumerable<string>? ignoreQuery)
    {
        var keys = ResolveAllKeys();
        try
        {
            if (!SignedUrlCodec.TryParseTarget(url, absolute, out var prefix, out var rawQuery, out _))
                return false;

            if (!SignedUrlCodec.TryParseQuerySegments(rawQuery, out var segments))
                return false;

            var ignored = BuildIgnoredSet(ignoreQuery);
            if (!TryExtractVerificationData(segments, ignored, out var signatureHex, out var canonicalParts))
                return false;

            Span<byte> providedMac = stackalloc byte[HMACSHA256.HashSizeInBytes];
            if (!SignedUrlCodec.TryDecodeSignature(signatureHex, providedMac))
                return false;

            var canonicalUrl = SignedUrlCodec.FormatUrl(prefix, canonicalParts, fragment: null);
            return MatchesAnyKey(keys, canonicalUrl, providedMac);
        }
        finally
        {
            ZeroKeys(keys);
        }
    }

    private bool TryExtractVerificationData(
        List<SignedUrlCodec.QuerySegment> segments,
        HashSet<string> ignored,
        out string signatureHex,
        out List<string> canonicalParts)
    {
        signatureHex = string.Empty;
        canonicalParts = new List<string>(segments.Count);
        var hasSignature = false;
        var hasExpires = false;

        foreach (var segment in segments)
        {
            if (string.Equals(segment.DecodedKey, SignedUrlCodec.SignatureParameter, StringComparison.OrdinalIgnoreCase))
            {
                if (hasSignature || segment.RawValue is null || !SignedUrlCodec.TryDecodeComponent(segment.RawValue, out signatureHex))
                    return false;
                hasSignature = true;
                continue;
            }

            if (string.Equals(segment.DecodedKey, SignedUrlCodec.ExpiresParameter, StringComparison.OrdinalIgnoreCase))
            {
                if (hasExpires || !IsValidFutureExpiry(segment.RawValue))
                    return false;
                hasExpires = true;
                canonicalParts.Add(segment.RawSegment);
                continue;
            }

            if (!ignored.Contains(segment.DecodedKey))
                canonicalParts.Add(segment.RawSegment);
        }

        return hasSignature;
    }

    private bool IsValidFutureExpiry(string? rawValue) =>
        rawValue is not null
        && SignedUrlCodec.TryDecodeComponent(rawValue, out var decoded)
        && SignedUrlCodec.TryParseUnixSeconds(decoded, out var expiresUnix)
        && expiresUnix > timeProvider.GetUtcNow().ToUnixTimeSeconds();

    private HashSet<string> BuildIgnoredSet(IEnumerable<string>? ignoreQuery)
    {
        var ignored = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in options.Value.DefaultIgnoredQueryParameters)
            AddIgnorable(ignored, parameter);
        foreach (var parameter in ignoreQuery ?? [])
            AddIgnorable(ignored, parameter);
        return ignored;
    }

    private static void AddIgnorable(HashSet<string> ignored, string? parameter)
    {
        if (!string.IsNullOrEmpty(parameter) && !SignedUrlCodec.IsReservedParameter(parameter))
            ignored.Add(parameter);
    }

    private string ComputeSignatureHex(string canonicalUrl)
    {
        var (primarySecret, _) = ResolveSecretSources();
        var key = DeriveForScope(SignedUrlCodec.ParseKeyBytes(primarySecret));
        try
        {
            var payload = Encoding.UTF8.GetBytes(canonicalUrl);
            Span<byte> mac = stackalloc byte[HMACSHA256.HashSizeInBytes];
            HMACSHA256.HashData(key, payload, mac);
            return Convert.ToHexStringLower(mac);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private byte[][] ResolveAllKeys()
    {
        var (primarySecret, previousSecrets) = ResolveSecretSources();
        var keys = new byte[1 + previousSecrets.Count][];
        try
        {
            keys[0] = DeriveForScope(SignedUrlCodec.ParseKeyBytes(primarySecret));
            for (var i = 0; i < previousSecrets.Count; i++)
                keys[i + 1] = DeriveForScope(SignedUrlCodec.ParseKeyBytes(previousSecrets[i]));
            return keys;
        }
        catch
        {
            ZeroKeys(keys);
            throw;
        }
    }

    private byte[] DeriveForScope(byte[] rawKey)
    {
        if (isolationScope?.Current is not { } current)
            return rawKey;
        try
        {
            return IsolationKey.DeriveKey(rawKey, current);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(rawKey);
        }
    }

    private (Secret Primary, IReadOnlyList<Secret> Previous) ResolveSecretSources()
    {
        var configured = options.Value;
        if (configured.Key is not null)
            return (configured.Key, configured.PreviousKeys);

        var encryption = applicationOptions?.Get<EncryptionOptions>();
        if (encryption?.Key is not null)
            return (encryption.Key, encryption.PreviousKeys);

        throw new InvalidOperationException("No signing key has been configured. Set SignedUrlOptions.Key or APP_KEY.");
    }

    private static bool MatchesAnyKey(byte[][] keys, string canonicalUrl, ReadOnlySpan<byte> providedMac)
    {
        var payload = Encoding.UTF8.GetBytes(canonicalUrl);
        Span<byte> expectedMac = stackalloc byte[HMACSHA256.HashSizeInBytes];
        foreach (var key in keys)
        {
            HMACSHA256.HashData(key, payload, expectedMac);
            if (CryptographicOperations.FixedTimeEquals(expectedMac, providedMac))
                return true;
        }

        return false;
    }

    private static void ZeroKeys(byte[][] keys)
    {
        foreach (var key in keys)
        {
            if (key is not null)
                CryptographicOperations.ZeroMemory(key);
        }
    }

    private static void EnsureNoReservedParameters(List<SignedUrlCodec.QuerySegment> segments, string paramName)
    {
        foreach (var segment in segments)
        {
            if (SignedUrlCodec.IsReservedParameter(segment.DecodedKey))
                throw new ArgumentException($"URL must not contain the reserved '{segment.DecodedKey}' query parameter.", paramName);
        }
    }

    private static string FormatUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return uri.IsAbsoluteUri ? uri.AbsoluteUri : uri.OriginalString;
    }
}
