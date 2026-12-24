namespace Larasharp.Framework.Http.Cookies;

/// <summary>Configures cookie encryption and plaintext exceptions for cookie middleware.</summary>
public sealed class CookieEncryptionOptions
{
    public const string MaintenanceBypassCookie = "larasharp_maintenance";

    /// <summary>When true (default), cookies not listed in <see cref="Except"/> are encrypted and authenticated.</summary>
    public bool Encrypt { get; set; } = true;

    /// <summary>Cookie names or trailing-'*' prefixes left in plaintext. Includes <see cref="MaintenanceBypassCookie"/> by default.</summary>
    public ISet<string> Except { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        MaintenanceBypassCookie,
    };

    /// <summary>Returns true when the named cookie should bypass encryption and decryption.</summary>
    public bool IsExcepted(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Validate();
        if (!Encrypt || Except.Contains(name))
            return true;

        foreach (var pattern in Except)
        {
            if (pattern.Length > 1
                && pattern[^1] == '*'
                && name.StartsWith(pattern.AsSpan(0, pattern.Length - 1), StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal void Validate()
    {
        if (Except.Contains("*"))
            throw new ArgumentException("Wildcard '*' alone is not allowed in CookieEncryptionOptions.Except. Set Encrypt = false to disable cookie encryption.", nameof(Except));
    }

    internal CookieEncryptionOptions Clone()
    {
        var copy = new CookieEncryptionOptions { Encrypt = Encrypt };
        copy.Except.Clear();
        foreach (var name in Except)
            copy.Except.Add(name);
        return copy;
    }
}
