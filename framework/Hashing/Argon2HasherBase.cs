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
    private readonly string expectedAlgorithm;
    private readonly ArgonOptions defaults;

    private protected Argon2HasherBase(Argon2Type type, string name, string expectedAlgorithm, ArgonOptions? options)
    {
        var resolved = options ?? new ArgonOptions();
        ValidateOptions(resolved.Memory, resolved.Time, resolved.Threads);
        this.type = type;
        Name = name;
        this.expectedAlgorithm = expectedAlgorithm;
        defaults = resolved;
    }

    public string Name { get; }

    public HashInfo Info(string hashedValue) => HashFormatParser.Parse(hashedValue);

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
        var info = HashFormatParser.Parse(hashedValue);
        if (!string.Equals(info.AlgorithmName, expectedAlgorithm, StringComparison.Ordinal))
        {
            if (verify)
                throw new InvalidOperationException($"This password does not use the {expectedAlgorithm} algorithm.");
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

        var info = HashFormatParser.Parse(hashedValue);
        if (!string.Equals(info.AlgorithmName, expectedAlgorithm, StringComparison.Ordinal))
            return true;

        return !OptionMatches(info, "memory_cost", memory)
            || !OptionMatches(info, "time_cost", time)
            || !OptionMatches(info, "threads", threads);
    }

    public bool IsHashed(string value) => HashFormatParser.IsHashed(value);

    private static void ValidateOptions(int memory, int time, int threads)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(memory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(time);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(threads);
    }

    private static bool OptionMatches(HashInfo info, string key, int expected) =>
        info.Options.TryGetValue(key, out var actual) && actual == expected;
}
