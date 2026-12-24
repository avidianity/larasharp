using Larasharp.Framework.Encryption;
using Larasharp.Framework.Encryption.Contracts;
using Larasharp.Framework.Http.Contracts;
using Microsoft.AspNetCore.Http.Features;

namespace Larasharp.Framework.Http.Cookies;

internal sealed class EncryptingResponseCookiesFeature(
    IResponseCookies inner,
    IEncrypter? encrypter,
    CookieEncryptionOptions encryptionOptions,
    string? isolationScope) : IResponseCookiesFeature
{
    private readonly EncryptingResponseCookies cookies = new(inner, encrypter, encryptionOptions, isolationScope);

    public IResponseCookies Cookies => cookies;

    internal void AppendPreEncrypted(string key, string encryptedValue, CookieOptions options) =>
        cookies.AppendPreEncrypted(key, encryptedValue, options);

    private sealed class EncryptingResponseCookies(
        IResponseCookies inner,
        IEncrypter? encrypter,
        CookieEncryptionOptions encryptionOptions,
        string? isolationScope) : IResponseCookies
    {
        public void Append(string key, string value) =>
            Append(key, value, new CookieOptions());

        public void Append(string key, string value, CookieOptions options)
        {
            CookieValidator.ValidateName(key);
            CookieValidator.ValidateValue(value);
            CookieValidator.ValidateOptions(key, options);

            if (encryptionOptions.IsExcepted(key) || IsEmptyExpiredDeletion(value, options))
            {
                CookieValidator.ValidateSize(key, value, encrypted: false);
                inner.Append(key, value, options);
                return;
            }

            var activeEncrypter = encrypter
                ?? throw new InvalidOperationException("Cookie encryption is enabled, but no IEncrypter service is registered.");
            if (activeEncrypter is Encrypter)
                CookieValidator.ValidateEncryptedPlaintextSize(key, value, activeEncrypter.Cipher);
            var prefixed = CookieValuePrefix.Create(key, activeEncrypter.Key.Span, isolationScope) + value;
            var encrypted = activeEncrypter.EncryptString(prefixed);
            CookieValidator.ValidateSize(key, encrypted, encrypted: true);
            inner.Append(key, encrypted, options);
        }

        internal void AppendPreEncrypted(string key, string encryptedValue, CookieOptions options)
        {
            CookieValidator.ValidateName(key);
            CookieValidator.ValidateOptions(key, options);
            inner.Append(key, encryptedValue, options);
        }

        public void Append(ReadOnlySpan<KeyValuePair<string, string>> keyValuePairs, CookieOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            foreach (var (key, value) in keyValuePairs)
                Append(key, value, options);
        }

        public void Delete(string key)
        {
            CookieValidator.ValidateName(key);
            if (key.StartsWith("__Host-", StringComparison.OrdinalIgnoreCase))
            {
                inner.Delete(key, new CookieOptions { Path = "/", Secure = true });
                return;
            }

            if (key.StartsWith("__Secure-", StringComparison.OrdinalIgnoreCase))
            {
                inner.Delete(key, new CookieOptions { Secure = true });
                return;
            }

            inner.Delete(key);
        }

        public void Delete(string key, CookieOptions options)
        {
            CookieValidator.ValidateName(key);
            CookieValidator.ValidateOptions(key, options);
            inner.Delete(key, options);
        }

        private static bool IsEmptyExpiredDeletion(string value, CookieOptions options) =>
            value.Length == 0 && options.Expires is { } expires && expires <= DateTimeOffset.UnixEpoch;
    }
}
