namespace Larasharp.Framework.Hashing.Contracts;

/// <summary>Hashes passwords with one algorithm. Packages register it as a keyed service under the name of the driver.</summary>
public interface IHasher
{
    string Name { get; }

    /// <summary>Reads the settings of a hash, or returns <see cref="HashInfo.Unknown"/> when another algorithm made it.</summary>
    HashInfo Info(string hashedValue);

    string Make(string value, HashParameters? options = null);

    bool Check(string value, string hashedValue, HashParameters? options = null);

    /// <summary>Tells whether the hash has other settings, or whether another algorithm made it.</summary>
    bool NeedsRehash(string hashedValue, HashParameters? options = null);

    /// <summary>Tells whether the algorithm of this driver made the value.</summary>
    /// <remarks>
    /// <see langword="false"/> does not mean plain text: another driver, or one that is not installed, can have made the value.
    /// Never call <see cref="Make"/> on a stored value only because of it, or you destroy that hash.
    /// </remarks>
    bool IsHashed(string value);
}
