using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Hashing;

/// <summary>Argon2 password hashing settings.</summary>
public sealed record ArgonOptions(int Memory = 65536, int Threads = 1, int Time = 4, bool? Verify = null) : ISettings<ArgonOptions>
{
    /// <summary>The highest accepted memory cost in KiB, equal to 2 GiB.</summary>
    public const int MaxMemory = 2 * 1024 * 1024;

    /// <summary>The highest accepted number of threads.</summary>
    public const int MaxThreads = 64;

    /// <summary>The highest accepted number of iterations.</summary>
    public const int MaxTime = 100;

    public static string Section => "hashing.argon2";

    public static ArgonOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(
            Memory: env.Int("ARGON_MEMORY", defaultValue: 65536),
            Threads: env.Int("ARGON_THREADS", defaultValue: 1),
            Time: env.Int("ARGON_TIME", defaultValue: 4),
            Verify: null);
    }

    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (Memory is <= 0 or > MaxMemory)
            throw new InvalidDataException("ARGON_MEMORY");
        if (Threads is <= 0 or > MaxThreads)
            throw new InvalidDataException("ARGON_THREADS");
        if (Time is <= 0 or > MaxTime)
            throw new InvalidDataException("ARGON_TIME");
    }
}
