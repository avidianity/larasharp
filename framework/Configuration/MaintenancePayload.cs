using System.Security.Cryptography;
using System.Text;

namespace Larasharp.Framework.Configuration;

/// <summary>Maintenance mode response and bypass configuration.</summary>
public sealed record MaintenancePayload(
    int Status = StatusCodes.Status503ServiceUnavailable,
    int? RetryAfterSeconds = null,
    string? Secret = null,
    IReadOnlyList<string>? Except = null,
    string? Message = null,
    DateTimeOffset? ActivatedAt = null)
{
    private static readonly byte[] CookieScope = "larasharp-maintenance"u8.ToArray();

    /// <summary>Validates status code and retry interval bounds.</summary>
    public void Validate()
    {
        if (Status is < 400 or > 599)
            throw new ArgumentOutOfRangeException(nameof(Status), Status, "Maintenance status must be between 400 and 599.");
        if (RetryAfterSeconds is <= 0)
            throw new ArgumentOutOfRangeException(nameof(RetryAfterSeconds), RetryAfterSeconds, "Retry-After seconds must be positive.");
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="candidate"/> matches the configured bypass secret in constant time.</summary>
    public bool MatchesSecret(string? candidate)
    {
        if (string.IsNullOrEmpty(Secret) || string.IsNullOrEmpty(candidate))
            return false;
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(Secret));
        var actualHash = SHA256.HashData(Encoding.UTF8.GetBytes(candidate));
        return CryptographicOperations.FixedTimeEquals(expectedHash, actualHash);
    }

    /// <summary>Computes the signed bypass cookie value for the configured secret.</summary>
    public string? CookieToken() =>
        string.IsNullOrEmpty(Secret)
            ? null
            : Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), CookieScope));

    /// <summary>Returns <see langword="true"/> when <paramref name="cookieValue"/> matches the signed bypass cookie token.</summary>
    public bool MatchesCookie(string? cookieValue)
    {
        var expected = CookieToken();
        if (expected is null || string.IsNullOrEmpty(cookieValue))
            return false;
        var expectedBytes = Encoding.ASCII.GetBytes(expected);
        var actualBytes = Encoding.ASCII.GetBytes(cookieValue);
        return expectedBytes.Length == actualBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    /// <summary>Returns <see langword="true"/> when <paramref name="path"/> is excluded from maintenance mode.</summary>
    public bool IsExcluded(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (Except is null || Except.Count == 0)
            return false;
        var normalized = path.TrimEnd('/');
        foreach (var pattern in Except)
        {
            if (MatchesPattern(normalized, pattern))
                return true;
        }
        return false;
    }

    private static bool MatchesPattern(string normalizedPath, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
            return false;
        var candidate = pattern[0] == '/' ? pattern : "/" + pattern;
        if (candidate.EndsWith("/*", StringComparison.Ordinal))
        {
            var prefix = candidate[..^2];
            return normalizedPath.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                || normalizedPath.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);
        }
        return normalizedPath.Equals(candidate.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
    }
}
