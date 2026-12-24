using System.Text;

namespace Larasharp.Framework.Http.Contracts;

internal static class CookieValidator
{
    private const string Separators = "()<>@,;:\\\"/[]?={}";
    private const int CookiePrefixBytes = 65;
    private const int AesBlockBytes = 16;
    private const int GcmJsonOverheadBytes = 78;
    private const int CbcJsonOverheadBytes = 126;

    internal static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        foreach (var ch in name)
        {
            if (ch <= 0x20 || ch >= 0x7F || Separators.Contains(ch, StringComparison.Ordinal))
                throw new ArgumentException($"Cookie name '{name}' contains an invalid character.", nameof(name));
        }
    }

    internal static void ValidateValue(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        foreach (var ch in value)
        {
            if (ch < 0x20 || ch == 0x7F)
                throw new ArgumentException("Cookie value must not contain ASCII control characters.", nameof(value));
        }
    }

    internal static void ValidatePath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (path[0] != '/' || HasForbiddenAttributeChars(path))
            throw new ArgumentException($"Cookie path '{path}' must start with '/' and contain only printable ASCII characters excluding ';'.", nameof(path));
        if (path.Length > HttpCookie.MaxAttributeValueBytes)
            throw new ArgumentException($"Cookie path exceeds the {HttpCookie.MaxAttributeValueBytes}-byte attribute limit ({path.Length} bytes).", nameof(path));
    }

    internal static void ValidateDomain(string? domain)
    {
        if (domain is null)
            return;
        if (domain.Length == 0 || HasForbiddenAttributeChars(domain) || domain.Any(char.IsWhiteSpace))
            throw new ArgumentException($"Cookie domain '{domain}' must be non-empty printable ASCII without whitespace or ';'.", nameof(domain));
        if (domain.Length > HttpCookie.MaxAttributeValueBytes)
            throw new ArgumentException($"Cookie domain exceeds the {HttpCookie.MaxAttributeValueBytes}-byte attribute limit ({domain.Length} bytes).", nameof(domain));
    }

    internal static void ValidateSameSite(SameSiteMode sameSite, bool secure)
    {
        if (sameSite == SameSiteMode.None && !secure)
            throw new ArgumentException("Cookies with SameSite=None must also set Secure=true.", nameof(sameSite));
    }

    internal static void ValidatePrefix(string name, string? path, string? domain, bool secure)
    {
        if (name.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase))
        {
            if (!secure || !string.Equals(path, "/", StringComparison.Ordinal) || domain is not null)
                throw new ArgumentException("Cookies with the '__Host-' prefix must set Secure=true, Path=\"/\", and omit Domain.", nameof(name));
            return;
        }

        if (name.StartsWith("__Secure-", StringComparison.OrdinalIgnoreCase) && !secure)
            throw new ArgumentException("Cookies with the '__Secure-' prefix must set Secure=true.", nameof(secure));
    }

    internal static void ValidateOptions(string name, CookieOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Path is not null)
            ValidatePath(options.Path);
        ValidateDomain(options.Domain);
        ValidateSameSite(options.SameSite, options.Secure);
        ValidatePrefix(name, options.Path, options.Domain, options.Secure);
    }

    internal static void ValidateSize(string name, string value, bool encrypted)
    {
        var encodedValue = Uri.EscapeDataString(value);
        var byteCount = name.Length + encodedValue.Length;
        if (byteCount <= HttpCookie.MaxNameAndValueBytes)
            return;

        if (encrypted)
            throw new InvalidOperationException($"Encrypted cookie '{name}' name and value exceed the {HttpCookie.MaxNameAndValueBytes}-byte browser limit ({byteCount} bytes).");

        throw new ArgumentException($"Cookie '{name}' name and value exceed the {HttpCookie.MaxNameAndValueBytes}-byte browser limit ({byteCount} bytes).", nameof(value));
    }

    internal static void ValidateEncryptedPlaintextSize(string name, string plaintextValue, string cipher)
    {
        var plaintextBytes = CookiePrefixBytes + Encoding.UTF8.GetByteCount(plaintextValue);
        var isGcm = cipher.EndsWith("GCM", StringComparison.OrdinalIgnoreCase);
        var ciphertextBytes = isGcm
            ? plaintextBytes
            : ((plaintextBytes / AesBlockBytes) + 1) * AesBlockBytes;
        var valueBase64Bytes = 4 * ((ciphertextBytes + 2) / 3);
        var jsonBytes = (isGcm ? GcmJsonOverheadBytes : CbcJsonOverheadBytes) + valueBase64Bytes;
        var outerBase64Bytes = 4 * ((jsonBytes + 2) / 3);
        var paddingBytes = (3 - (jsonBytes % 3)) % 3;
        var wireValueBytes = outerBase64Bytes + (2 * paddingBytes);
        var totalBytes = name.Length + wireValueBytes;

        if (totalBytes > HttpCookie.MaxNameAndValueBytes)
            throw new InvalidOperationException($"Encrypted cookie '{name}' name and value exceed the {HttpCookie.MaxNameAndValueBytes}-byte browser limit ({totalBytes} bytes).");
    }

    private static bool HasForbiddenAttributeChars(string value) =>
        value.Any(static ch => ch < 0x20 || ch >= 0x7F || ch == ';');
}
