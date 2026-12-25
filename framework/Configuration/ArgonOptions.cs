namespace Larasharp.Framework.Configuration;

/// <summary>Argon2 password hashing settings.</summary>
public sealed record ArgonOptions(int Memory = 65536, int Threads = 1, int Time = 4, bool Verify = true)
{
    /// <summary>The highest accepted memory cost in KiB, equal to 2 GiB.</summary>
    public const int MaxMemory = 2 * 1024 * 1024;

    /// <summary>The highest accepted number of threads.</summary>
    public const int MaxThreads = 64;

    /// <summary>The highest accepted number of iterations.</summary>
    public const int MaxTime = 100;
}
