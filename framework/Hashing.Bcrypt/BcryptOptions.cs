using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;

namespace Larasharp.Framework.Hashing;

/// <summary>Bcrypt password hashing settings.</summary>
public sealed record BcryptOptions(int Rounds = 12, bool? Verify = null, int? Limit = null) : ISettings<BcryptOptions>
{
    internal const int MinRounds = 4;
    internal const int MaxRounds = 31;
    internal const int MaxLimit = 72;

    public static string Section => "hashing.bcrypt";

    public static BcryptOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(
            Rounds: env.Int("BCRYPT_ROUNDS", defaultValue: 12),
            Verify: null,
            Limit: env.OptionalInt("BCRYPT_LIMIT"));
    }

    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (Rounds is < MinRounds or > MaxRounds)
            throw SettingsError.Invalid("BCRYPT_ROUNDS");
        if (Limit is <= 0 or > MaxLimit)
            throw SettingsError.Invalid("BCRYPT_LIMIT");
    }
}
