using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Hashing.Drivers;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Hashing;

public sealed class HashManagerAndProviderTests
{
    private static readonly HashingOptions FastOptions = new("bcrypt")
    {
        Bcrypt = new BcryptOptions(Rounds: 4, Verify: true, Limit: null),
        Argon = new ArgonOptions(Memory: 1024, Threads: 1, Time: 1, Verify: true),
    };

    [Fact]
    public void ResolvesBuiltInDriversAliasesCustomExtensionsAndVerifiesConfiguration()
    {
        var manager = new HashManager(FastOptions);
        Assert.Equal("bcrypt", manager.Name);
        Assert.IsType<BcryptHasher>(manager.Driver());
        Assert.IsType<BcryptHasher>(manager.Driver("bcrypt"));
        Assert.IsType<Argon2IHasher>(manager.Driver("argon"));
        Assert.Same(manager.Driver("argon"), manager.Driver("argon2i"));
        Assert.IsType<Argon2IdHasher>(manager.Driver("argon2id"));
        Assert.Throws<InvalidOperationException>(() => manager.Driver("unknown"));

        var bcryptHash = manager.Make("secret");
        var argon2iHash = manager.Driver("argon2i").Make("secret");
        var argon2idHash = manager.Driver("argon2id").Make("secret");

        Assert.True(manager.Check("secret", bcryptHash));
        Assert.False(manager.NeedsRehash(bcryptHash));
        Assert.Equal("bcrypt", manager.Info(bcryptHash).AlgorithmName);
        Assert.True(manager.IsHashed(bcryptHash));
        Assert.True(manager.IsHashed(argon2iHash));
        Assert.True(manager.IsHashed(argon2idHash));
        Assert.False(manager.IsHashed("plain"));

        Assert.True(manager.VerifyConfiguration(bcryptHash));
        Assert.False(manager.VerifyConfiguration(argon2iHash));
        Assert.False(manager.VerifyConfiguration(argon2idHash));
        Assert.False(manager.VerifyConfiguration("not-a-hash"));
        Assert.False(manager.VerifyConfiguration(""));

        var argonManager = new HashManager(FastOptions with { Driver = "argon" });
        Assert.True(argonManager.VerifyConfiguration(argon2iHash));
        Assert.False(argonManager.VerifyConfiguration(argon2idHash));

        var argonAliasManager = new HashManager(FastOptions with { Driver = "argon2i" });
        Assert.Equal("argon", argonAliasManager.Name);
        Assert.True(argonAliasManager.VerifyConfiguration(argon2iHash));

        var argonIdManager = new HashManager(FastOptions with { Driver = "argon2id" });
        Assert.True(argonIdManager.VerifyConfiguration(argon2idHash));
        Assert.False(argonIdManager.VerifyConfiguration(bcryptHash));

        var custom = new PrefixHasher();
        manager.Extend("prefix", custom);
        Assert.Same(custom, manager.Driver("prefix"));
        Assert.Equal("prefix:hello", manager.Driver("prefix").Make("hello"));
        Assert.True(manager.IsHashed("prefix:hello"));
        Assert.False(manager.IsHashed(""));

        var customDefault = new HashManager("prefix", [custom]);
        Assert.True(customDefault.IsHashed("prefix:hello"));
        Assert.False(customDefault.IsHashed("other:hello"));
        Assert.True(customDefault.VerifyConfiguration("prefix:hello"));
        Assert.False(customDefault.VerifyConfiguration("other:hello"));
    }

    [Fact]
    public async Task RegistersSingletonsViaServiceProviderAndApplicationServices()
    {
        var token = TestContext.Current.CancellationToken;
        var providerModule = new HashingServiceProvider();

        var bareServices = new ServiceCollection();
        providerModule.Register(bareServices);
        await using (var bareProvider = bareServices.BuildServiceProvider())
        {
            await providerModule.BootAsync(bareProvider, token);
            var manager = bareProvider.GetRequiredService<IHashManager>();
            Assert.Same(manager, bareProvider.GetRequiredService<IHasher>());
            Assert.Same(bareProvider.GetRequiredService<BcryptHasher>(), manager.Driver("bcrypt"));
            Assert.Same(bareProvider.GetRequiredService<Argon2IHasher>(), manager.Driver("argon"));
            Assert.Same(bareProvider.GetRequiredService<Argon2IdHasher>(), manager.Driver("argon2id"));
            Assert.Same(manager, new ApplicationServices(bareProvider).Hash);
        }

        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nHASH_DRIVER=argon2id\nARGON_MEMORY=1024\nARGON_TIME=1\n", token);
        var appOptions = ApplicationOptions.Load(fixture.PathName);

        var configuredServices = new ServiceCollection();
        configuredServices.AddSingleton(appOptions);
        providerModule.Register(configuredServices);
        await using (var configuredProvider = configuredServices.BuildServiceProvider())
        {
            await providerModule.BootAsync(configuredProvider, token);
            var manager = configuredProvider.GetRequiredService<IHashManager>();
            Assert.Equal("argon2id", manager.Name);
            var hash = manager.Make("configured-secret");
            Assert.True(manager.Check("configured-secret", hash));
        }

        var invalidServices = new ServiceCollection();
        invalidServices.AddSingleton(new HashingOptions("missing-driver"));
        providerModule.Register(invalidServices);
        await using var invalidProvider = invalidServices.BuildServiceProvider();
        await Assert.ThrowsAsync<InvalidOperationException>(() => providerModule.BootAsync(invalidProvider, token));
    }

    [Fact]
    public void EmitsTelemetrySpansAndMetricsWithoutRecordingPasswordsOrHashes()
    {
        const string password = "never-log-this-password-9942";
        var activities = new ConcurrentBag<Activity>();
        var operations = new ConcurrentBag<(string Operation, string Driver)>();
        var durations = new ConcurrentBag<double>();

        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == HashingTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => activities.Add(activity),
        };
        ActivitySource.AddActivityListener(activityListener);

        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == HashingTelemetry.SourceName)
                listener.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            if (instrument.Name == "hashing.operations")
                operations.Add((ReadTag(tags, "hashing.operation"), ReadTag(tags, "hashing.driver")));
        });
        meterListener.SetMeasurementEventCallback<double>((instrument, value, _, _) =>
        {
            if (instrument.Name == "hashing.duration")
                durations.Add(value);
        });
        meterListener.Start();

        var manager = new HashManager(FastOptions);
        var hash = manager.Make(password);
        Assert.True(manager.Check(password, hash));
        Assert.False(manager.NeedsRehash(hash));

        var argonHash = manager.Driver("argon2id").Make(password);
        Assert.Throws<InvalidOperationException>(() => manager.Check(password, argonHash));

        Assert.Contains(activities, activity => activity.DisplayName == "hash.make");
        Assert.Contains(activities, activity => activity.DisplayName == "hash.check" && activity.Status == ActivityStatusCode.Error);
        Assert.Contains(activities, activity => activity.DisplayName == "hash.needs_rehash");
        Assert.Contains(operations, entry => entry is ("make", "bcrypt"));
        Assert.Contains(operations, entry => entry is ("check", "bcrypt"));
        Assert.Contains(operations, entry => entry is ("needs_rehash", "bcrypt"));
        Assert.NotEmpty(durations);

        foreach (var activity in activities)
        {
            Assert.DoesNotContain(password, activity.DisplayName, StringComparison.Ordinal);
            Assert.DoesNotContain(hash, activity.DisplayName, StringComparison.Ordinal);
            if (activity.StatusDescription is not null)
            {
                Assert.DoesNotContain(password, activity.StatusDescription, StringComparison.Ordinal);
                Assert.DoesNotContain(hash, activity.StatusDescription, StringComparison.Ordinal);
            }
            foreach (var tag in activity.TagObjects)
            {
                var serialized = tag.Value?.ToString() ?? "";
                Assert.DoesNotContain(password, serialized, StringComparison.Ordinal);
                Assert.DoesNotContain(hash, serialized, StringComparison.Ordinal);
                Assert.DoesNotContain(argonHash, serialized, StringComparison.Ordinal);
            }
        }
    }

    private static string ReadTag(ReadOnlySpan<KeyValuePair<string, object?>> tags, string name)
    {
        foreach (var tag in tags)
        {
            if (tag.Key == name)
                return tag.Value?.ToString() ?? "";
        }
        return "";
    }

    private sealed class PrefixHasher : IHasher
    {
        public string Name => "prefix";

        public HashInfo Info(string hashedValue) =>
            hashedValue.StartsWith("prefix:", StringComparison.Ordinal)
                ? new HashInfo("prefix", "prefix", ReadOnlyDictionary<string, int>.Empty)
                : HashInfo.Unknown;

        public string Make(string value, HashParameters? options = null) => "prefix:" + value;

        public bool Check(string value, string hashedValue, HashParameters? options = null) =>
            string.Equals(hashedValue, "prefix:" + value, StringComparison.Ordinal);

        public bool NeedsRehash(string hashedValue, HashParameters? options = null) =>
            !hashedValue.StartsWith("prefix:", StringComparison.Ordinal);

        public bool IsHashed(string value) => value.StartsWith("prefix:", StringComparison.Ordinal);
    }
}
