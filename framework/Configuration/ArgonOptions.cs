namespace Larasharp.Framework.Configuration;

/// <summary>Argon2 password hashing settings.</summary>
public sealed record ArgonOptions(int Memory = 65536, int Threads = 1, int Time = 4, bool Verify = true);
