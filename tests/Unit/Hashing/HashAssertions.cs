using Larasharp.Framework.Hashing.Contracts;
using Xunit;

namespace Larasharp.Tests.Unit.Hashing;

internal static class HashAssertions
{
    internal static string AssertRoundTripAndTamperRejection(IHasher hasher, string password, string expectedPrefix)
    {
        var hash = hasher.Make(password);
        Assert.StartsWith(expectedPrefix, hash, StringComparison.Ordinal);
        Assert.True(hasher.IsHashed(hash));
        Assert.True(hasher.Check(password, hash));
        Assert.False(hasher.Check(password + "-wrong", hash));
        Assert.False(hasher.Check(password, ""));

        var tampered = hash[..^1] + (hash[^1] == 'A' ? 'B' : 'A');
        Assert.False(hasher.Check(password, tampered));
        return hash;
    }
}
