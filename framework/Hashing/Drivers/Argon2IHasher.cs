using Isopoh.Cryptography.Argon2;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Hashing.Drivers;

/// <summary>Argon2i password hashing driver producing PHC-encoded $argon2i$ hashes.</summary>
public sealed class Argon2IHasher(ArgonOptions? options = null)
    : Argon2HasherBase(Argon2Type.DataIndependentAddressing, "argon", "argon2i", options);
