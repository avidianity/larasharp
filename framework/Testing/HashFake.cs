using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Hashing.Contracts;

namespace Larasharp.Framework.Testing;

/// <summary>Hashes quickly and without a library in tests. The hashes are easy to break, so never store them for real users.</summary>
public sealed class HashFake : IHasher
{
    /// <summary>The name of the driver. Production hosts do not register it, so <c>HASH_DRIVER=fake</c> only works where <see cref="HashFake"/> is registered (such as <see cref="TestApplication"/>).</summary>
    public const string DriverName = "fake";

    private const string Prefix = "$fake$";
    private const int SaltLength = 8;
    private static readonly HashInfo FakeInfo = new(DriverName, DriverName, ReadOnlyDictionary<string, int>.Empty);

    /// <inheritdoc />
    public string Name => DriverName;

    /// <inheritdoc />
    public HashInfo Info(string hashedValue) => IsHashed(hashedValue) ? FakeInfo : HashInfo.Unknown;

    /// <inheritdoc />
    public string Make(string value, HashParameters? options = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        return Compute(value, RandomNumberGenerator.GetHexString(SaltLength));
    }

    /// <inheritdoc />
    public bool Check(string value, string hashedValue, HashParameters? options = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (string.IsNullOrEmpty(hashedValue))
            return false;
        if (IsHashed(hashedValue))
            return Compute(value, hashedValue.Substring(Prefix.Length, SaltLength)) == hashedValue;
        return options?.Verify == false
            ? false
            : throw new InvalidOperationException("This password does not use the fake algorithm.");
    }

    /// <inheritdoc />
    public bool NeedsRehash(string hashedValue, HashParameters? options = null) => !IsHashed(hashedValue);

    /// <inheritdoc />
    public bool IsHashed(string value) =>
        value is not null
        && value.Length == Prefix.Length + SaltLength + SHA256.HashSizeInBytes * 2
        && value.StartsWith(Prefix, StringComparison.Ordinal);

    private static string Compute(string value, string salt) =>
        Prefix + salt + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(salt + value)));
}
