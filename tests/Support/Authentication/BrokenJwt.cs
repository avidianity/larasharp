using Larasharp.Framework.Authentication;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Support.Authentication;

/// <summary>Signs tokens that contain a lone surrogate, which is valid JSON syntax and not valid text.</summary>
internal static class BrokenJwt
{
    private const string Broken = "\"\\ud800\"";

    /// <summary>Gets the part of the token that breaks, and the name and value of the JSON member that breaks it.</summary>
    public static TheoryData<string, string, string> Variants => new()
    {
        { "header", "\"alg\"", Broken },
        { "header", "\"kid\"", Broken },
        { "header", "\"typ\"", Broken },
        { "header", Broken, "1" },
        { "payload", "\"alg\"", Broken },
        { "payload", "\"kid\"", Broken },
        { "payload", "\"typ\"", Broken },
        { "payload", Broken, "1" },
    };

    /// <summary>Creates a token with a valid signature whose only defect is the given member.</summary>
    internal static string Create(JwtAlgorithm algorithm, JwtSigningKey key, string type, string part, string name, string value)
    {
        var header = Members(("\"alg\"", $"\"{algorithm.ToHeaderName()}\""), ("\"typ\"", $"\"{type}\""));
        var payload = Members(("\"sub\"", "\"alice\""), ("\"typ\"", "\"access\""), ("\"exp\"", "4102444800"));
        (part == "header" ? header : payload)[name] = value;
        var content = $"{Encode(header)}.{Encode(payload)}";
        return $"{content}.{JwtCrypto.Base64UrlEncode(JwtCrypto.Sign(algorithm, key, Encoding.ASCII.GetBytes(content)))}";
    }

    private static Dictionary<string, string> Members(params (string Name, string Value)[] members) =>
        members.ToDictionary(member => member.Name, member => member.Value, StringComparer.Ordinal);

    private static string Encode(Dictionary<string, string> members) => JwtCrypto.Base64UrlEncode(
        Encoding.UTF8.GetBytes($"{{{string.Join(',', members.Select(member => $"{member.Key}:{member.Value}"))}}}"));
}
