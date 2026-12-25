using System.Security.Cryptography;
using System.Text;
using Isopoh.Cryptography.Argon2;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Hashing.Contracts;

namespace Larasharp.Framework.Hashing;

/// <summary>Shared Argon2 password hashing base implementation for Argon2i and Argon2id drivers.</summary>
public abstract class Argon2HasherBase : IHasher
{
    private const int SaltLengthBytes = 16;
    private const int HashLengthBytes = 32;

    private readonly Argon2Type type;
    private readonly string algorithm;
    private readonly ArgonOptions defaults;

    private protected Argon2HasherBase(Argon2Type type, string name, string algorithm, ArgonOptions? options)
    {
        var resolved = options ?? new ArgonOptions();
        ValidateOptions(resolved.Memory, resolved.Time, resolved.Threads);
        this.type = type;
        Name = name;
        this.algorithm = algorithm;
        defaults = resolved;
    }

    public string Name { get; }

    public HashInfo Info(string hashedValue) => Argon2HashFormat.Parse(hashedValue, algorithm);

    public string Make(string value, HashParameters? options = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        var memory = options?.Memory ?? defaults.Memory;
        var time = options?.Time ?? defaults.Time;
        var threads = options?.Threads ?? defaults.Threads;
        ValidateOptions(memory, time, threads);

        var passwordBytes = Encoding.UTF8.GetBytes(value);
        try
        {
            var config = new Argon2Config
            {
                Type = type,
                Version = Argon2Version.Nineteen,
                TimeCost = time,
                MemoryCost = memory,
                Lanes = threads,
                Threads = threads,
                HashLength = HashLengthBytes,
                Salt = RandomNumberGenerator.GetBytes(SaltLengthBytes),
                Password = passwordBytes,
                ClearPassword = true,
            };
            return Argon2.Hash(config);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    public bool Check(string value, string hashedValue, HashParameters? options = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (string.IsNullOrEmpty(hashedValue))
            return false;

        var verify = options?.Verify ?? defaults.Verify;
        if (!IsHashed(hashedValue))
        {
            if (verify)
                throw new InvalidOperationException($"This password does not use the {algorithm} algorithm.");
            return false;
        }

        return Argon2.Verify(hashedValue, value);
    }

    public bool NeedsRehash(string hashedValue, HashParameters? options = null)
    {
        var memory = options?.Memory ?? defaults.Memory;
        var time = options?.Time ?? defaults.Time;
        var threads = options?.Threads ?? defaults.Threads;
        ValidateOptions(memory, time, threads);

        var info = Info(hashedValue);
        return !OptionMatches(info, "memory_cost", memory)
            || !OptionMatches(info, "time_cost", time)
            || !OptionMatches(info, "threads", threads);
    }

    public bool IsHashed(string value) => Info(value).IsKnown;

    private static void ValidateOptions(int memory, int time, int threads)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(memory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(time);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(threads);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(memory, ArgonOptions.MaxMemory);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(time, ArgonOptions.MaxTime);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(threads, ArgonOptions.MaxThreads);
    }

    private static bool OptionMatches(HashInfo info, string key, int expected) =>
        info.Options.TryGetValue(key, out var actual) && actual == expected;
}
