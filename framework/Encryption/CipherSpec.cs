namespace Larasharp.Framework.Encryption;

internal sealed record CipherSpec(string Name, int KeySize, int IvSize, int TagSize, bool IsAead)
{
    internal static readonly CipherSpec Aes256Gcm = new("AES-256-GCM", KeySize: 32, IvSize: 12, TagSize: 16, IsAead: true);
    internal static readonly CipherSpec Aes128Gcm = new("AES-128-GCM", KeySize: 16, IvSize: 12, TagSize: 16, IsAead: true);
    internal static readonly CipherSpec Aes256Cbc = new("AES-256-CBC", KeySize: 32, IvSize: 16, TagSize: 0, IsAead: false);
    internal static readonly CipherSpec Aes128Cbc = new("AES-128-CBC", KeySize: 16, IvSize: 16, TagSize: 0, IsAead: false);

    internal static bool TryResolve(string? cipher, out CipherSpec spec)
    {
        if (string.Equals(cipher, Aes256Gcm.Name, StringComparison.OrdinalIgnoreCase))
        {
            spec = Aes256Gcm;
            return true;
        }
        if (string.Equals(cipher, Aes128Gcm.Name, StringComparison.OrdinalIgnoreCase))
        {
            spec = Aes128Gcm;
            return true;
        }
        if (string.Equals(cipher, Aes256Cbc.Name, StringComparison.OrdinalIgnoreCase))
        {
            spec = Aes256Cbc;
            return true;
        }
        if (string.Equals(cipher, Aes128Cbc.Name, StringComparison.OrdinalIgnoreCase))
        {
            spec = Aes128Cbc;
            return true;
        }

        spec = null!;
        return false;
    }

    internal static CipherSpec Resolve(string cipher) =>
        TryResolve(cipher, out var spec)
            ? spec
            : throw new ArgumentException($"Unsupported cipher '{cipher}'. Supported ciphers are AES-256-GCM, AES-128-GCM, AES-256-CBC, and AES-128-CBC.", nameof(cipher));

    internal static bool IsSupported(ReadOnlySpan<byte> key, string? cipher) =>
        TryResolve(cipher, out var spec) && key.Length == spec.KeySize;
}
