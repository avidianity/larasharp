using Larasharp.Framework.Authentication;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Authentication;
using Xunit;

namespace Larasharp.Tests.Unit.Authentication.Jwt;

public sealed class BrokenJwtTests
{
    [Theory]
    [MemberData(nameof(BrokenJwt.Variants), MemberType = typeof(BrokenJwt))]
    public void LoneSurrogateMakesTheTokenMalformed(string part, string name, string value)
    {
        var key = JwtSigningKey.FromSymmetric(new Secret(new string('k', 32)));
        var service = new JwtTokenService(new JwtOptions { SigningKey = key });
        var token = BrokenJwt.Create(JwtAlgorithm.HS256, key, "JWT", part, name, value);
        Assert.False(service.TryValidate(token, out var parsed, out var reason));
        Assert.Null(parsed);
        Assert.Equal("malformed_" + part, reason);
    }
}
