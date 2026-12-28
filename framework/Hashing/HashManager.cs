using System.Collections.Concurrent;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Hashing.Contracts;

namespace Larasharp.Framework.Hashing;

/// <summary>Finds the hashing drivers of the installed packages and hashes passwords with the default one.</summary>
public sealed class HashManager : IHashManager
{
    private readonly ConcurrentDictionary<string, IHasher> explicitDrivers = new(StringComparer.Ordinal);
    private readonly IServiceProvider? services;
    private readonly string defaultDriver;

    /// <summary>Uses the drivers that packages register as keyed <see cref="IHasher"/> services.</summary>
    public HashManager(string defaultDriver, IServiceProvider services)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultDriver);
        ArgumentNullException.ThrowIfNull(services);
        this.defaultDriver = defaultDriver;
        this.services = services;
    }

    /// <summary>Uses only the given drivers, without dependency injection.</summary>
    public HashManager(string defaultDriver, IEnumerable<IHasher> drivers)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultDriver);
        ArgumentNullException.ThrowIfNull(drivers);
        this.defaultDriver = defaultDriver;
        foreach (var driver in drivers)
        {
            ArgumentNullException.ThrowIfNull(driver);
            explicitDrivers[driver.Name] = driver;
        }
    }

    public string Name => Driver().Name;

    public IHasher Driver(string? name = null)
    {
        var target = string.IsNullOrWhiteSpace(name) ? defaultDriver : name;
        return explicitDrivers.GetValueOrDefault(target)
            ?? services?.GetKeyedService<IHasher>(target)
            ?? throw MissingDriver(target);
    }

    private static InvalidOperationException MissingDriver(string target)
    {
        var message = $"No installed package registers the hash driver '{target}'.";
        if (SettingsError.DriverPackageName("HASH_DRIVER", target) is { } package)
        {
            var driver = package[(package.LastIndexOf('.', StringComparison.Ordinal) + 1)..];
            message += $" Install {package}. In TestApplication, use .ConfigureServices(services => new {driver}HashingServiceProvider().Register(services)).";
        }
        return new InvalidOperationException(message);
    }

    public void Extend(string name, IHasher driver)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(driver);
        explicitDrivers[name] = driver;
    }

    public HashInfo Info(string hashedValue) =>
        AllDrivers().Select(driver => driver.Info(hashedValue)).FirstOrDefault(static info => info.IsKnown) ?? HashInfo.Unknown;

    public string Make(string value, HashParameters? options = null)
    {
        var driver = Driver();
        return HashingTelemetry.Execute("make", driver.Name, () => driver.Make(value, options));
    }

    public bool Check(string value, string hashedValue, HashParameters? options = null)
    {
        var driver = Driver();
        return HashingTelemetry.Execute("check", driver.Name, () => driver.Check(value, hashedValue, options));
    }

    public bool NeedsRehash(string hashedValue, HashParameters? options = null)
    {
        var driver = Driver();
        return HashingTelemetry.Execute("needs_rehash", driver.Name, () => driver.NeedsRehash(hashedValue, options));
    }

    /// <summary>Tells whether an installed driver made the value.</summary>
    /// <remarks>
    /// A hash whose package is missing also gives <see langword="false"/>.
    /// Never call <see cref="Make"/> on a stored value only because of it, or you destroy that hash.
    /// </remarks>
    public bool IsHashed(string value) =>
        !string.IsNullOrEmpty(value) && AllDrivers().Any(driver => driver.IsHashed(value));

    public bool VerifyConfiguration(string value) =>
        !string.IsNullOrEmpty(value) && Driver().IsHashed(value);

    private IEnumerable<IHasher> AllDrivers() =>
        [Driver(), .. explicitDrivers.Values, .. services?.GetKeyedServices<IHasher>(KeyedService.AnyKey) ?? []];
}
