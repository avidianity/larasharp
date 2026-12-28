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
        if (ResolveDriver(services) is { } driver)
            services.CheckDriver<IHasher>("HASH_DRIVER", driver);
        else if (services.GetKeyedServices<IHasher>(KeyedService.AnyKey).Any())
            throw SettingsError.Missing("HASH_DRIVER");
    }

    /// <summary>Resolves a driver's optional <c>Verify</c> flag against <see cref="Verify"/> when <see cref="HashingOptions"/> is registered.</summary>
    public static bool? ResolveVerify(IServiceProvider services, bool? driverVerify)
    {
        ArgumentNullException.ThrowIfNull(services);
        return driverVerify ?? services.GetService<HashingOptions>()?.Verify;
    }

    internal string? ResolveDriver(IServiceProvider services) =>
        string.IsNullOrWhiteSpace(Driver)
            ? services.GetService<DefaultHashDriver>()?.Name
            : Driver;
}
