using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Filesystem;

public sealed class FileLinkSignerTests
{
    private static readonly Uri Address = new("https://localhost/files/a.txt");

    [Fact]
    public void EveryDiskAndEveryScopeHasItsOwnKey()
    {
        var secret = new Secret(new string('a', 64));
        byte[][] keys =
        [
            FileLinkSigner.KeyOf(secret, null, null),
            FileLinkSigner.KeyOf(secret, "other", null),
            FileLinkSigner.KeyOf(secret, null, "aa"),
            FileLinkSigner.KeyOf(secret, null, "bb"),
            FileLinkSigner.KeyOf(secret, "other", "aa"),
        ];

        for (var signer = 0; signer < keys.Length; signer++)
        {
            var signed = new Uri(Address + new FileLinkSigner(keys[signer], Now).CreateQuery(Address, TimeSpan.FromMinutes(1)));
            for (var reader = 0; reader < keys.Length; reader++)
                Assert.Equal(signer == reader, new FileLinkSigner(keys[reader], Now).IsValid(signed));
        }

        static DateTimeOffset Now() => DateTimeOffset.UnixEpoch;
    }
}
