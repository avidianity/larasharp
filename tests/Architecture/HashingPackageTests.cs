using System.Reflection;
using Larasharp.Framework.Authentication;
using Larasharp.Framework.Hashing;
using Larasharp.Framework.Hashing.Drivers;
using Larasharp.Framework.OAuth;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Testing;
using Xunit;

namespace Larasharp.Tests.Architecture;

public sealed class HashingPackageTests
{
    private const string Bcrypt = "BCrypt-Net-Next";
    private const string Argon2 = "Isopoh.Cryptography.Argon2";

    [Fact]
    public void EachLibraryComesOnlyWithItsOwnPackage()
    {
        Assembly[] packages =
        [
            typeof(HashManager).Assembly,
            typeof(JwtTokenService).Assembly,
            typeof(OAuthServiceProvider).Assembly,
            typeof(CellsTenancyServiceProvider).Assembly,
            typeof(HashFake).Assembly,
        ];
        Assert.All(packages, package =>
        {
            var closure = PackageClosure.Of(package);
            Assert.Contains("Larasharp.Foundation", closure);
            Assert.DoesNotContain(Bcrypt, closure);
            Assert.DoesNotContain(Argon2, closure);
        });

        var bcrypt = PackageClosure.Of(typeof(BcryptHasher).Assembly);
        Assert.Contains(Bcrypt, bcrypt);
        Assert.DoesNotContain(Argon2, bcrypt);

        var argon2 = PackageClosure.Of(typeof(Argon2IdHasher).Assembly);
        Assert.Contains(Argon2, argon2);
        Assert.DoesNotContain(Bcrypt, argon2);
    }
}
