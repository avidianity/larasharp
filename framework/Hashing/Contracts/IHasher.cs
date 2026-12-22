namespace Larasharp.Framework.Hashing.Contracts;

/// <summary>Contract for password hashing drivers.</summary>
public interface IHasher
{
    string Name { get; }

    HashInfo Info(string hashedValue);

    string Make(string value, HashParameters? options = null);

    bool Check(string value, string hashedValue, HashParameters? options = null);

    bool NeedsRehash(string hashedValue, HashParameters? options = null);

    bool IsHashed(string value);
}
