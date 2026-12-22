using System.Collections.Concurrent;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Hashing.Drivers;

namespace Larasharp.Framework.Hashing;

/// <summary>Manages password hashing drivers, custom extensions, and telemetry-instrumented default hashing.</summary>
public sealed class HashManager : IHashManager
{
    private readonly ConcurrentDictionary<string, IHasher> drivers = new(StringComparer.OrdinalIgnoreCase);
    private readonly string defaultDriver;

    public HashManager(HashingOptions? options = null)
        : this(ResolveDefaultDriver(options), BuildDefaultDrivers(options))
    {
    }

    public HashManager(string defaultDriver, IEnumerable<IHasher> drivers)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultDriver);
        ArgumentNullException.ThrowIfNull(drivers);
        this.defaultDriver = defaultDriver;
        foreach (var driver in drivers)
        {
            ArgumentNullException.ThrowIfNull(driver);
            this.drivers[driver.Name] = driver;
        }
    }

    public string Name => Driver().Name;

    public IHasher Driver(string? name = null)
    {
        var target = string.IsNullOrWhiteSpace(name) ? defaultDriver : name;
        if (drivers.TryGetValue(target, out var direct))
            return direct;
        if (string.Equals(target, "argon2i", StringComparison.OrdinalIgnoreCase)
            && drivers.TryGetValue("argon", out var argon))
        {
            return argon;
        }

        throw new InvalidOperationException($"Hash driver '{target}' is not supported.");
    }

    public void Extend(string name, IHasher driver)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(driver);
        drivers[name] = driver;
    }

    public HashInfo Info(string hashedValue) => Driver().Info(hashedValue);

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

    public bool IsHashed(string value)
    {
        if (string.IsNullOrEmpty(value))
            return false;

        var active = Driver();
        if (active.IsHashed(value))
            return true;

        foreach (var driver in drivers.Values)
        {
            if (!ReferenceEquals(driver, active) && driver.IsHashed(value))
                return true;
        }

        return false;
    }

    public bool VerifyConfiguration(string value)
    {
        if (string.IsNullOrEmpty(value))
            return false;

        var driver = Driver();
        var info = driver.Info(value);
        if (!info.IsKnown)
            return false;

        var expectedAlgorithm = string.Equals(driver.Name, "argon", StringComparison.OrdinalIgnoreCase)
            ? "argon2i"
            : driver.Name;
        return string.Equals(info.AlgorithmName, expectedAlgorithm, StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveDefaultDriver(HashingOptions? options) =>
        (options ?? new HashingOptions()).Driver;

    private static IHasher[] BuildDefaultDrivers(HashingOptions? options)
    {
        var resolved = options ?? new HashingOptions();
        return
        [
            new BcryptHasher(resolved.Bcrypt),
            new Argon2IHasher(resolved.Argon),
            new Argon2IdHasher(resolved.Argon),
        ];
    }
}
