namespace Larasharp.Framework.Hashing.Contracts;

/// <summary>
/// Hashes with the default driver and gives access to the others by name.
/// <see cref="IHasher.Info"/> and <see cref="IHasher.IsHashed"/> ask every installed driver.
/// </summary>
public interface IHashManager : IHasher
{
    IHasher Driver(string? name = null);

    void Extend(string name, IHasher driver);

    /// <summary>Tells whether the default driver made the hash.</summary>
    bool VerifyConfiguration(string value);
}
