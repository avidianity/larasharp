using Larasharp.Framework.Hashing;
using Larasharp.Framework.Hashing.Drivers;
using Xunit;

namespace Larasharp.Tests.Unit.Hashing;

public sealed class BcryptHasherTests
{
    private static readonly BcryptOptions FastOptions = new(Rounds: 4, Verify: true, Limit: null);

    [Fact]
    public void MakeAndCheckProducePhpCompatibleHashesAndRejectInvalidInputs()
    {
        var hasher = new BcryptHasher(FastOptions);
        Assert.Equal("bcrypt", hasher.Name);

        var hash = HashAssertions.AssertRoundTripAndTamperRejection(hasher, "correct-horse-battery-staple", "$2y$04$");
        Assert.Equal(60, hash.Length);

        var php2a = "$2a$" + hash[4..];
        var php2b = "$2b$" + hash[4..];
        Assert.True(hasher.Check("correct-horse-battery-staple", php2a));
        Assert.True(hasher.Check("correct-horse-battery-staple", php2b));
        Assert.Equal("bcrypt", hasher.Info(php2a).AlgorithmName);
        Assert.Equal("bcrypt", hasher.Info(php2b).AlgorithmName);
    }

    [Fact]
    public void InfoAndNeedsRehashInspectCostAndAlgorithm()
    {
        var hasher = new BcryptHasher(FastOptions);
        var hash = hasher.Make("secret");

        var info = hasher.Info(hash);
        Assert.True(info.IsKnown);
        Assert.Equal("bcrypt", info.Algorithm);
        Assert.Equal("bcrypt", info.AlgorithmName);
        Assert.Equal(4, info.Options["cost"]);

        Assert.False(hasher.NeedsRehash(hash));
        Assert.True(hasher.NeedsRehash(hash, new HashParameters { Rounds = 5 }));
        Assert.True(new BcryptHasher().NeedsRehash(hash));
        Assert.True(hasher.NeedsRehash("not-a-hash"));

        var higherCost = hasher.Make("secret", new HashParameters { Rounds = 5 });
        Assert.Equal(5, hasher.Info(higherCost).Options["cost"]);
        Assert.True(hasher.NeedsRehash(higherCost));
        Assert.False(hasher.NeedsRehash(higherCost, new HashParameters { Rounds = 5 }));
    }

    [Fact]
    public void EnforcesUtf8ByteLimitAndAlgorithmVerification()
    {
        var limited = new BcryptHasher(new BcryptOptions(Rounds: 4, Verify: true, Limit: 72));
        var exact72 = new string('a', 72);
        var hash = limited.Make(exact72);
        Assert.True(limited.Check(exact72, hash));
        Assert.False(limited.Check(exact72 + "extra-beyond-72-bytes", hash));

        Assert.Throws<ArgumentException>(() => limited.Make(new string('a', 73)));
        Assert.Throws<ArgumentException>(() => limited.Make(new string('\u00e9', 37)));

        var defaultLimited = new BcryptHasher(FastOptions);
        Assert.Throws<ArgumentException>(() => defaultLimited.Make(new string('a', 73)));
        Assert.False(defaultLimited.Check(exact72 + "extra", hash));
        var shortHash = defaultLimited.Make("1234567890");
        Assert.True(defaultLimited.Check("1234567890", shortHash, new HashParameters { Limit = 10 }));
        Assert.False(defaultLimited.Check("12345678901", shortHash, new HashParameters { Limit = 10 }));
        foreach (var invalidLimit in new[] { 0, -1, 73 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new BcryptHasher(new BcryptOptions(Rounds: 4, Limit: invalidLimit)));
            Assert.Throws<ArgumentOutOfRangeException>(() => defaultLimited.Make("1234567890", new HashParameters { Limit = invalidLimit }));
            Assert.Throws<ArgumentOutOfRangeException>(() => defaultLimited.Check("1234567890", shortHash, new HashParameters { Limit = invalidLimit }));
        }

        Assert.Throws<ArgumentException>(() => defaultLimited.Make("12345678901", new HashParameters { Limit = 10 }));

        var argonHash = new Argon2IdHasher(new ArgonOptions(Memory: 1024, Threads: 1, Time: 1)).Make("secret");
        Assert.Throws<InvalidOperationException>(() => defaultLimited.Check("secret", argonHash));
        Assert.Throws<InvalidOperationException>(() => defaultLimited.Check("secret", "plain-text"));
        Assert.False(defaultLimited.Check("secret", argonHash, new HashParameters { Verify = false }));

        var nonVerifying = new BcryptHasher(new BcryptOptions(Rounds: 4, Verify: false));
        Assert.False(nonVerifying.Check("secret", argonHash));
        Assert.False(nonVerifying.Check("secret", "plain-text"));
    }

    [Fact]
    public void ParsesInvalidStringsAsUnknownAndValidatesParameters()
    {
        var hasher = new BcryptHasher(FastOptions);
        string[] invalid =
        [
            "",
            "plain-text",
            "$2y$04$short",
            "$2x$04$" + new string('a', 53),
            "$2y$03$" + new string('a', 53),
            "$2y$32$" + new string('a', 53),
            "$2y$ab$" + new string('a', 53),
            "$2y$04!" + new string('a', 53),
            "$2y$04$" + new string('!', 53),
        ];

        foreach (var candidate in invalid)
        {
            var info = hasher.Info(candidate);
            Assert.False(info.IsKnown);
            Assert.Null(info.Algorithm);
            Assert.Equal("unknown", info.AlgorithmName);
            Assert.Empty(info.Options);
            Assert.False(hasher.IsHashed(candidate));
        }

        foreach (var invalidRounds in new[] { 3, 32 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new BcryptHasher(new BcryptOptions(Rounds: invalidRounds)));
            Assert.Throws<ArgumentOutOfRangeException>(() => hasher.Make("secret", new HashParameters { Rounds = invalidRounds }));
            Assert.Throws<ArgumentOutOfRangeException>(() => hasher.NeedsRehash("hash", new HashParameters { Rounds = invalidRounds }));
        }

        Assert.Throws<ArgumentNullException>(() => hasher.Make(null!));
        Assert.Throws<ArgumentNullException>(() => hasher.Check(null!, "hash"));
    }
}
