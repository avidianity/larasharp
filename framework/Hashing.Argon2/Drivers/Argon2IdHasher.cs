using Isopoh.Cryptography.Argon2;
using Larasharp.Framework.Configuration;

namespace Larasharp.Framework.Hashing.Drivers;

/// <summary>Argon2id password hashing driver producing PHC-encoded $argon2id$ hashes.</summary>
public sealed class Argon2IdHasher(ArgonOptions? options = null)
    : Argon2HasherBase(Argon2Type.HybridAddressing, "argon2id", "argon2id", options);
