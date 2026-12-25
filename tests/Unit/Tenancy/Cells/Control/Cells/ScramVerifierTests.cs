using Larasharp.Framework.Support;
using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Control.Cells;

public sealed class ScramVerifierTests
{
    /// <summary>The messages and proofs come from the example in RFC 7677.</summary>
    [Fact]
    public void TheKeysFitTheExampleOfTheStandard()
    {
        const string Salt = "W22ZaJ0SNY7soEsUEjb6gQ==";
        const string Nonce = "rOprNGfwEbeRWgbNEkqO%hvYDpWUa2RaTCAfuxFIlj)hNlF$k0";
        var messages = Encoding.ASCII.GetBytes($"n=user,r=rOprNGfwEbeRWgbNEkqO,r={Nonce},s={Salt},i=4096,c=biws,r={Nonce}");

        var verifier = ScramVerifier.Create(new Secret("pencil"), Convert.FromBase64String(Salt));

        Assert.StartsWith($"SCRAM-SHA-256$4096:{Salt}$", verifier, StringComparison.Ordinal);
        var keys = verifier.Split('$')[2].Split(':').Select(Convert.FromBase64String).ToArray();
        Assert.Equal("6rriTRBi23WpRR/wtup+mMhUZUn/dB5nLTJRsjl95G4=", Convert.ToBase64String(HMACSHA256.HashData(keys[1], messages)));
        var proof = Convert.FromBase64String("dHzbZapWIk4jUhN+Ute9ytag9zjfMHgsqmmiz7AndVQ=");
        var clientKey = proof.Zip(HMACSHA256.HashData(keys[0], messages), static (left, right) => (byte)(left ^ right)).ToArray();
        Assert.Equal(keys[0], SHA256.HashData(clientKey));
    }

    [Fact]
    public void EachVerifierHasItsOwnSalt() =>
        Assert.NotEqual(ScramVerifier.Create(new Secret("pencil")), ScramVerifier.Create(new Secret("pencil")));

    [Theory]
    [InlineData("pässword")]
    [InlineData("pass\nword")]
    public void APasswordThatClientsCouldChangeIsRefused(string password)
    {
        var error = Assert.Throws<TenancyException>(() => ScramVerifier.Create(new Secret(password)));

        Assert.DoesNotContain(password, error.Message, StringComparison.Ordinal);
    }
}
