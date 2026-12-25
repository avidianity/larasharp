using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Filesystem;

public sealed class FileSignatureTests
{
    private static readonly Uri Address = new("https://localhost/files/a.txt");

    [Fact]
    public void EveryDiskAndEveryScopeHasItsOwnKey()
    {
        var secret = new Secret(new string('a', 64));
        byte[][] keys =
        [
            FileSignature.KeyOf(secret, null, null),
            FileSignature.KeyOf(secret, "other", null),
            FileSignature.KeyOf(secret, null, "aa"),
            FileSignature.KeyOf(secret, null, "bb"),
            FileSignature.KeyOf(secret, "other", "aa"),
        ];

        for (var signer = 0; signer < keys.Length; signer++)
        {
            var signed = new Uri(Address + new FileSignature(keys[signer], Now).CreateQuery(Address, TimeSpan.FromMinutes(1)));
            for (var reader = 0; reader < keys.Length; reader++)
                Assert.Equal(signer == reader, new FileSignature(keys[reader], Now).IsValid(signed));
        }

        static DateTimeOffset Now() => DateTimeOffset.UnixEpoch;
    }
}
