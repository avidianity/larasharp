namespace Larasharp.Framework.Validation.Rules;

/// <summary>Fluent builder for Laravel 13 <c>Rule.Password()</c> strength constraints.</summary>
public sealed class PasswordConstraintRule() : RuleDescriptor("password")
{
    /// <summary>Minimum required character length.</summary>
    public int? MinLength { get; private set; }

    /// <summary>Requires at least one letter.</summary>
    public bool RequireLetters { get; private set; }

    /// <summary>Requires both uppercase and lowercase letters.</summary>
    public bool RequireMixedCase { get; private set; }

    /// <summary>Requires at least one digit.</summary>
    public bool RequireNumbers { get; private set; }

    /// <summary>Requires at least one symbol character.</summary>
    public bool RequireSymbols { get; private set; }

    /// <summary>When non-null, checks password breach databases allowing at most this many occurrences.</summary>
    public int? UncompromisedThreshold { get; private set; }

    /// <summary>Sets the minimum required password length.</summary>
    public PasswordConstraintRule Min(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        MinLength = length;
        return this;
    }

    /// <summary>Requires at least one letter.</summary>
    public PasswordConstraintRule Letters()
    {
        RequireLetters = true;
        return this;
    }

    /// <summary>Requires both uppercase and lowercase letters.</summary>
    public PasswordConstraintRule MixedCase()
    {
        RequireMixedCase = true;
        return this;
    }

    /// <summary>Requires at least one numeric digit.</summary>
    public PasswordConstraintRule Numbers()
    {
        RequireNumbers = true;
        return this;
    }

    /// <summary>Requires at least one symbol character.</summary>
    public PasswordConstraintRule Symbols()
    {
        RequireSymbols = true;
        return this;
    }

    /// <summary>Requires the password to not appear in compromised password datasets beyond <paramref name="threshold"/>.</summary>
    public PasswordConstraintRule Uncompromised(int threshold = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(threshold);
        UncompromisedThreshold = threshold;
        return this;
    }
}
