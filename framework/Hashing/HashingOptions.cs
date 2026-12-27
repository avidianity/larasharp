using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Hashing.Contracts;

namespace Larasharp.Framework.Hashing;

/// <summary>Password hashing driver choice and verification settings.</summary>
public sealed record HashingOptions(string? Driver = null, bool Verify = true) : ISettings<HashingOptions>
{
    public static string Section => "hashing";

    public static HashingOptions Read(Env env)
    {
        ArgumentNullException.ThrowIfNull(env);
        return new(env.OptionalString("HASH_DRIVER"), env.Bool("HASH_VERIFY", defaultValue: true));
    }

    public void Check(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.CheckDriver<IHasher>("HASH_DRIVER", ResolveDriver(services) ?? "");
    }

    internal string? ResolveDriver(IServiceProvider services) =>
        string.IsNullOrWhiteSpace(Driver)
            ? services.GetService<DefaultHashDriver>()?.Name
            : Driver;
}
