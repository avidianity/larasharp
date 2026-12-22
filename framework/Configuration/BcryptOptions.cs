namespace Larasharp.Framework.Configuration;

/// <summary>Bcrypt password hashing settings.</summary>
public sealed record BcryptOptions(int Rounds = 12, bool Verify = true, int? Limit = null);
