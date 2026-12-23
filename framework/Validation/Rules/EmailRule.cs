namespace Larasharp.Framework.Validation.Rules;

/// <summary>Fluent builder for Laravel 13 <c>email</c> validation modes.</summary>
public sealed class EmailRule() : RuleDescriptor("email")
{
    /// <summary>Validates against RFC 5322 syntax.</summary>
    public bool Rfc { get; private set; }

    /// <summary>Rejects RFC warnings and obsolete syntax.</summary>
    public bool StrictMode { get; private set; }

    /// <summary>Requires the domain to publish valid DNS/MX records.</summary>
    public bool ValidateMx { get; private set; }

    /// <summary>Rejects mixed-script homograph spoofing characters.</summary>
    public bool SpoofCheck { get; private set; }

    /// <summary>Applies standard ASCII filter validation.</summary>
    public bool FilterMode { get; private set; }

    /// <summary>Applies Unicode-aware filter validation.</summary>
    public bool FilterUnicodeMode { get; private set; }

    /// <summary>Enables RFC 5322 email validation.</summary>
    public EmailRule RfcCompliant()
    {
        Rfc = true;
        return this;
    }

    /// <summary>Enables strict RFC email validation.</summary>
    public EmailRule Strict()
    {
        StrictMode = true;
        return this;
    }

    /// <summary>Enables DNS/MX record verification.</summary>
    public EmailRule ValidateMxRecord()
    {
        ValidateMx = true;
        return this;
    }

    /// <summary>Enables Unicode spoof detection.</summary>
    public EmailRule PreventSpoofing()
    {
        SpoofCheck = true;
        return this;
    }

    /// <summary>Enables ASCII filter validation.</summary>
    public EmailRule Filter()
    {
        FilterMode = true;
        return this;
    }

    /// <summary>Enables Unicode filter validation.</summary>
    public EmailRule FilterUnicode()
    {
        FilterUnicodeMode = true;
        return this;
    }
}
