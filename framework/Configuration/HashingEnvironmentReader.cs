namespace Larasharp.Framework.Configuration;

internal static class HashingEnvironmentReader
{
    private const int MinBcryptRounds = 4;
    private const int MaxBcryptRounds = 31;

    internal static HashingOptions Read(EnvironmentValues values)
    {
        var driver = values.Has("HASH_DRIVER")
            ? values.Choice("HASH_DRIVER", "bcrypt", "argon", "argon2i", "argon2id")
            : "bcrypt";
        var verify = values.OptionalBool("HASH_VERIFY", fallback: true);
        var rounds = ReadBcryptRounds(values);
        var limit = values.OptionalNumber("BCRYPT_LIMIT", int.MaxValue);
        var memory = values.OptionalNumber("ARGON_MEMORY", ArgonOptions.MaxMemory) ?? 65536;
        var threads = values.OptionalNumber("ARGON_THREADS", ArgonOptions.MaxThreads) ?? 1;
        var time = values.OptionalNumber("ARGON_TIME", ArgonOptions.MaxTime) ?? 4;

        return new HashingOptions(driver)
        {
            Bcrypt = new BcryptOptions(rounds, verify, limit),
            Argon = new ArgonOptions(memory, threads, time, verify),
        };
    }

    private static int ReadBcryptRounds(EnvironmentValues values)
    {
        var rounds = values.OptionalNumber("BCRYPT_ROUNDS", MaxBcryptRounds) ?? 12;
        if (rounds < MinBcryptRounds)
            throw new InvalidDataException("BCRYPT_ROUNDS");
        return rounds;
    }
}
