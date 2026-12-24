using Microsoft.AspNetCore.Http.Features;
using System.Buffers.Binary;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Http.Cookies;

internal sealed class DecryptedRequestCookiesFeature(IReadOnlyDictionary<string, string> cookies) : IRequestCookiesFeature
{
    private readonly DecryptedCookieCollection collection = new(cookies);

    public IRequestCookieCollection Cookies
    {
        get => collection;
        set => throw new NotSupportedException("Decrypted request cookies are read-only.");
    }

    internal string? ComputeCanonicalHash()
    {
        if (collection.Count == 0)
            return null;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var pair in collection.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            AppendLengthPrefixed(hash, pair.Key);
            AppendLengthPrefixed(hash, pair.Value);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void AppendLengthPrefixed(IncrementalHash hash, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> length = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }

    private sealed class DecryptedCookieCollection(IReadOnlyDictionary<string, string> values) : IRequestCookieCollection
    {
        public string? this[string key] => values.TryGetValue(key, out var value) ? value : null;

        public int Count => values.Count;

        public ICollection<string> Keys => [.. values.Keys];

        public bool ContainsKey(string key) => values.ContainsKey(key);

        public bool TryGetValue(string key, [NotNullWhen(true)] out string? value) =>
            values.TryGetValue(key, out value);

        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => values.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
