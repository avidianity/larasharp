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

            if (value is IReadOnlyList<string> items)
            {
                AddSequenceClaims(claimList, key, items);
                continue;
            }

            var text = FormatClaimValue(value);
            if (string.Equals(key, "role", StringComparison.Ordinal))
                claimList.Add(new Claim(ClaimTypes.Role, text));
            claimList.Add(new Claim(key, text));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claimList, authenticationType));
    }

    private static void AddSequenceClaims(List<Claim> claimList, string key, IReadOnlyList<string> items)
    {
        var isRole = string.Equals(key, "role", StringComparison.Ordinal)
            || string.Equals(key, "roles", StringComparison.Ordinal);
        foreach (var item in items)
        {
            if (isRole)
                claimList.Add(new Claim(ClaimTypes.Role, item));
            claimList.Add(new Claim(key, item));
        }
    }

    private static string FormatClaimValue(object value) => value switch
    {
        string text => text,
        bool flag => flag ? "true" : "false",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };
}
