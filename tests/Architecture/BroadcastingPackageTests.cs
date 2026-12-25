using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Drivers;
using Xunit;

namespace Larasharp.Tests.Architecture;

public sealed class BroadcastingPackageTests
{
    private const string Vendor = "BouncyCastle.Cryptography";

    [Fact]
    public void OnlyTheEncryptionPackageBringsTheCryptographyLibrary()
    {
        var core = PackageClosure.Of(typeof(BroadcastManager).Assembly);
        Assert.Contains("Larasharp.Foundation", core);
        Assert.DoesNotContain(Vendor, core);
        Assert.DoesNotContain(Vendor, PackageClosure.Of(typeof(RedisBroadcastDriver).Assembly));

        Assert.Contains(Vendor, PackageClosure.Of(typeof(BroadcastEncrypter).Assembly));
        Assert.Contains(Vendor, PackageClosure.Of(typeof(PusherBroadcastDriver).Assembly));
    }
}
