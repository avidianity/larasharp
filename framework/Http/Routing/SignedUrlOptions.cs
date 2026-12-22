using Larasharp.Framework.Support;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Http.Routing;

/// <summary>Configuration options for HMAC-SHA256 signed URL generation and validation.</summary>
public sealed class SignedUrlOptions
{
    /// <summary>
    /// Primary signing secret. Accepts <c>base64:...</c>, raw Base64, hexadecimal, or UTF-8 key material (at least 16 bytes; 32 bytes recommended).
    /// When null, <see cref="SignedUrlGenerator"/> falls back to <c>ApplicationOptions.Encryption.Key</c>.
    /// </summary>
    public Secret? Key { get; set; }

    /// <summary>Previous signing secrets accepted during verification for graceful key rotation.</summary>
    public IReadOnlyList<Secret> PreviousKeys { get; set; } = [];

    /// <summary>Query parameters always ignored when verifying signatures.</summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Configuration options property matching array-based allowlist conventions.")]
    public string[] DefaultIgnoredQueryParameters { get; set; } = [];
}
