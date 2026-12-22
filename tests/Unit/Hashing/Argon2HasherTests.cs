using Larasharp.Framework.Configuration;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Hashing.Contracts;
using Larasharp.Framework.Hashing.Drivers;
using Xunit;

namespace Larasharp.Tests.Unit.Hashing;

public sealed class Argon2HasherTests
{
    private static readonly ArgonOptions FastOptions = new(Memory: 1024, Threads: 1, Time: 1, Verify: true);

    [Fact]
    public void Argon2IdMakeCheckInfoAndRehashWorkEndToEnd()
    {
        var hasher = new Argon2IdHasher(FastOptions);
        Assert.Equal("argon2id", hasher.Name);
        AssertArgonDriverBehavior(hasher, "argon2id", new Argon2IdHasher());
    }

    [Fact]
    public void Argon2IMakeCheckInfoAndRehashWorkEndToEnd()
    {
        var hasher = new Argon2IHasher(FastOptions);
        Assert.Equal("argon", hasher.Name);
        AssertArgonDriverBehavior(hasher, "argon2i", new Argon2IHasher());
    }

    [Fact]
    public void EnforcesAlgorithmVerificationAcrossDrivers()
    {
        var argon2id = new Argon2IdHasher(FastOptions);
        var argon2i = new Argon2IHasher(FastOptions);
        var bcrypt = new BcryptHasher(new BcryptOptions(Rounds: 4));

        var idHash = argon2id.Make("secret");
        var iHash = argon2i.Make("secret");
        var bcryptHash = bcrypt.Make("secret");

        Assert.Throws<InvalidOperationException>(() => argon2id.Check("secret", iHash));
        Assert.Throws<InvalidOperationException>(() => argon2id.Check("secret", bcryptHash));
        Assert.Throws<InvalidOperationException>(() => argon2i.Check("secret", idHash));
        Assert.Throws<InvalidOperationException>(() => argon2i.Check("secret", bcryptHash));

        Assert.False(argon2id.Check("secret", iHash, new HashParameters { Verify = false }));
        Assert.False(argon2i.Check("secret", idHash, new HashParameters { Verify = false }));

        var relaxedId = new Argon2IdHasher(FastOptions with { Verify = false });
        var relaxedI = new Argon2IHasher(FastOptions with { Verify = false });
        Assert.False(relaxedId.Check("secret", bcryptHash));
        Assert.False(relaxedI.Check("secret", bcryptHash));

        Assert.True(argon2id.NeedsRehash(iHash));
        Assert.True(argon2id.NeedsRehash(bcryptHash));
        Assert.True(argon2i.NeedsRehash(idHash));
    }

    [Fact]
    public void RejectsMalformedPhcStringsAndInvalidArgonOptions()
    {
        var hasher = new Argon2IdHasher(FastOptions);
        string[] invalid =
        [
            "$argon2d$v=19$m=1024,t=1,p=1$c2FsdHNhbHRzYWx0$aGFzaGhhc2hoYXNo",
            "$argon2id$v=10$m=1024,t=1,p=1$c2FsdHNhbHRzYWx0$aGFzaGhhc2hoYXNo",
            "$argon2id$v=19$m=1024,t=1$c2FsdHNhbHRzYWx0$aGFzaGhhc2hoYXNo",
            "$argon2id$v=19$x=1024,t=1,p=1$c2FsdHNhbHRzYWx0$aGFzaGhhc2hoYXNo",
            "$argon2id$v=19$m=0,t=1,p=1$c2FsdHNhbHRzYWx0$aGFzaGhhc2hoYXNo",
            "$argon2id$v=19$m=1024,t=abc,p=1$c2FsdHNhbHRzYWx0$aGFzaGhhc2hoYXNo",
            "$argon2id$v=19$m=1024,t=1,p=1$short$aGFzaGhhc2hoYXNo",
            "$argon2id$v=19$m=1024,t=1,p=1$c2FsdHNhbHRzYWx0$short",
            "$argon2id$v=19$m=1024,t=1,p=1$c2FsdHNhbHRzYWx0!$aGFzaGhhc2hoYXNo",
            "$argon2id$v=19$m=1024,t=1,p=1$c2FsdHNhbHRzYWx0$aGFzaGhhc2hoY",
            "$argon2id$v=19$m=1024,t=1,p=1$c2FsdHNhbHRzYWx0$aGFzaGhhc2hoYXNo$extra",
        ];

        foreach (var candidate in invalid)
        {
            Assert.False(hasher.IsHashed(candidate));
            Assert.Equal("unknown", hasher.Info(candidate).AlgorithmName);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => new Argon2IdHasher(new ArgonOptions(Memory: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Argon2IdHasher(new ArgonOptions(Time: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Argon2IdHasher(new ArgonOptions(Threads: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Argon2IHasher(new ArgonOptions(Memory: -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => hasher.Make("secret", new HashParameters { Memory = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => hasher.NeedsRehash("hash", new HashParameters { Time = 0 }));
        Assert.Throws<ArgumentNullException>(() => hasher.Make(null!));
        Assert.Throws<ArgumentNullException>(() => hasher.Check(null!, "hash"));
    }

    private static void AssertArgonDriverBehavior(IHasher hasher, string expectedAlgo, IHasher defaultHasher)
    {
        var hash = HashAssertions.AssertRoundTripAndTamperRejection(
            hasher,
            "super-secret-passphrase",
            $"${expectedAlgo}$v=19$m=1024,t=1,p=1$");

        var info = hasher.Info(hash);
        Assert.True(info.IsKnown);
        Assert.Equal(expectedAlgo, info.Algorithm);
        Assert.Equal(expectedAlgo, info.AlgorithmName);
        Assert.Equal(1024, info.Options["memory_cost"]);
        Assert.Equal(1, info.Options["time_cost"]);
        Assert.Equal(1, info.Options["threads"]);

        Assert.False(hasher.NeedsRehash(hash));
        Assert.True(hasher.NeedsRehash(hash, new HashParameters { Memory = 2048 }));
        Assert.True(hasher.NeedsRehash(hash, new HashParameters { Time = 2 }));
        Assert.True(hasher.NeedsRehash(hash, new HashParameters { Threads = 2 }));
        Assert.True(defaultHasher.NeedsRehash(hash));

        var overridden = hasher.Make("secret", new HashParameters { Memory = 2048, Time = 2, Threads = 2 });
        var overriddenInfo = hasher.Info(overridden);
        Assert.Equal(2048, overriddenInfo.Options["memory_cost"]);
        Assert.Equal(2, overriddenInfo.Options["time_cost"]);
        Assert.Equal(2, overriddenInfo.Options["threads"]);
    }
}
