namespace Larasharp.Framework.Hashing.Contracts;

/// <summary>Coordinates named password hashing drivers and delegates default hashing operations.</summary>
public interface IHashManager : IHasher
{
    IHasher Driver(string? name = null);

    void Extend(string name, IHasher driver);

    bool VerifyConfiguration(string value);
}
