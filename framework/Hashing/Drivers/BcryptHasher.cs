using System.Text;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Hashing.Contracts;

namespace Larasharp.Framework.Hashing.Drivers;

/// <summary>Bcrypt password hashing driver producing PHP-compatible $2y$ hashes.</summary>
public sealed class BcryptHasher : IHasher
{
    private const int MinRounds = 4;
    private const int MaxRounds = 31;

    private readonly int defaultRounds;
    private readonly bool verifyAlgorithm;
    private readonly int? defaultLimit;

    public BcryptHasher(BcryptOptions? options = null)
    {
        var resolved = options ?? new BcryptOptions();
        ValidateRounds(resolved.Rounds);
        ValidateLimit(resolved.Limit);
        defaultRounds = resolved.Rounds;
        verifyAlgorithm = resolved.Verify;
        defaultLimit = resolved.Limit;
    }

    public string Name => "bcrypt";

    public HashInfo Info(string hashedValue) => HashFormatParser.Parse(hashedValue);

    public string Make(string value, HashParameters? options = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        var limit = options?.Limit ?? defaultLimit;
        ValidateLimit(limit);
        if (limit is { } maxBytes && Encoding.UTF8.GetByteCount(value) > maxBytes)
            throw new ArgumentException($"Password exceeds the maximum allowed length of {maxBytes} bytes.", nameof(value));

        var rounds = options?.Rounds ?? defaultRounds;
        ValidateRounds(rounds);

        var salt = BCrypt.Net.BCrypt.GenerateSalt(rounds, 'y');
        return BCrypt.Net.BCrypt.HashPassword(value, salt);
    }

    public bool Check(string value, string hashedValue, HashParameters? options = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (string.IsNullOrEmpty(hashedValue))
            return false;

        var verify = options?.Verify ?? verifyAlgorithm;
        var info = HashFormatParser.Parse(hashedValue);
        if (!string.Equals(info.AlgorithmName, Name, StringComparison.Ordinal))
        {
            if (verify)
                throw new InvalidOperationException("This password does not use the Bcrypt algorithm.");
            return false;
        }

        var limit = options?.Limit ?? defaultLimit;
        ValidateLimit(limit);
        if (limit is { } maxBytes && Encoding.UTF8.GetByteCount(value) > maxBytes)
            return false;

        return BCrypt.Net.BCrypt.Verify(value, hashedValue);
    }

    public bool NeedsRehash(string hashedValue, HashParameters? options = null)
    {
        var rounds = options?.Rounds ?? defaultRounds;
        ValidateRounds(rounds);

        var info = HashFormatParser.Parse(hashedValue);
        return !string.Equals(info.AlgorithmName, Name, StringComparison.Ordinal)
            || !info.Options.TryGetValue("cost", out var cost)
            || cost != rounds;
    }

    public bool IsHashed(string value) => HashFormatParser.IsHashed(value);

    private static void ValidateRounds(int rounds)
    {
        if (rounds is < MinRounds or > MaxRounds)
            throw new ArgumentOutOfRangeException(nameof(rounds), rounds, "Bcrypt rounds must be between 4 and 31.");
    }

    private static void ValidateLimit(int? limit)
    {
        if (limit is <= 0)
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "Bcrypt byte limit must be positive.");
    }
}
