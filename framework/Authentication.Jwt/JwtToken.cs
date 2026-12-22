using System.Collections;
using System.Globalization;
using System.Security.Claims;

namespace Larasharp.Framework.Authentication;

/// <summary>Immutable decoded representation of a validated JSON Web Token.</summary>
public sealed class JwtToken
{
    public JwtToken(
        IReadOnlyDictionary<string, object?> header,
        IReadOnlyDictionary<string, object?> claims,
        string? subject,
        string? tokenId,
        string? tokenType,
        string? issuer,
        IReadOnlyList<string> audiences,
        DateTimeOffset? issuedAt,
        DateTimeOffset? notBefore,
        DateTimeOffset? expiresAt,
        string? keyId)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(claims);
        ArgumentNullException.ThrowIfNull(audiences);

        Header = header;
        Claims = claims;
        Subject = subject;
        TokenId = tokenId;
        TokenType = tokenType;
        Issuer = issuer;
        Audiences = audiences;
        IssuedAt = issuedAt;
        NotBefore = notBefore;
        ExpiresAt = expiresAt;
        KeyId = keyId;
    }

    public IReadOnlyDictionary<string, object?> Header { get; }

    public IReadOnlyDictionary<string, object?> Claims { get; }

    public string? Subject { get; }

    public string? TokenId { get; }

    public string? TokenType { get; }

    public string? Issuer { get; }

    public IReadOnlyList<string> Audiences { get; }

    public string? Audience => Audiences.Count > 0 ? Audiences[0] : null;

    public DateTimeOffset? IssuedAt { get; }

    public DateTimeOffset? NotBefore { get; }

    public DateTimeOffset? ExpiresAt { get; }

    public string? KeyId { get; }

    private const string JsonClaimValueType = "JSON";

    /// <summary>Projects decoded JWT claims into an authenticated <see cref="ClaimsPrincipal"/>.</summary>
    public ClaimsPrincipal ToClaimsPrincipal(string authenticationType = "jwt")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(authenticationType);

        var claimList = new List<Claim>();
        if (!string.IsNullOrWhiteSpace(Subject))
            claimList.Add(new Claim(ClaimTypes.NameIdentifier, Subject));

        foreach (var (key, value) in Claims)
        {
            if (value is null)
                continue;

            AddClaimValue(claimList, key, value);
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claimList, authenticationType));
    }

    private static void AddClaimValue(List<Claim> claimList, string key, object value)
    {
        if (IsStructuredMap(value))
        {
            claimList.Add(new Claim(key, JwtJsonCodec.SerializeValue(value), JsonClaimValueType));
            return;
        }

        if (value is not string && value is IEnumerable items)
        {
            AddSequenceClaims(claimList, key, items);
            return;
        }

        AddScalarClaim(claimList, key, value);
    }

    private static void AddSequenceClaims(List<Claim> claimList, string key, IEnumerable items)
    {
        foreach (var item in items)
        {
            if (item is null)
                continue;

            if (IsStructuredValue(item))
            {
                claimList.Add(new Claim(key, JwtJsonCodec.SerializeValue(item), JsonClaimValueType));
                continue;
            }

            AddScalarClaim(claimList, key, item);
        }
    }

    private static void AddScalarClaim(List<Claim> claimList, string key, object value)
    {
        var text = FormatClaimValue(value);
        if (IsRoleClaim(key))
            claimList.Add(new Claim(ClaimTypes.Role, text));
        claimList.Add(new Claim(key, text));
    }

    private static bool IsRoleClaim(string key) =>
        string.Equals(key, "role", StringComparison.Ordinal)
        || string.Equals(key, "roles", StringComparison.Ordinal);

    private static bool IsStructuredMap(object value) =>
        value is IReadOnlyDictionary<string, object?> or IDictionary;

    private static bool IsStructuredValue(object value) =>
        IsStructuredMap(value) || (value is not string && value is IEnumerable);

    private static string FormatClaimValue(object value) => value switch
    {
        string text => text,
        bool flag => flag ? "true" : "false",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };
}
