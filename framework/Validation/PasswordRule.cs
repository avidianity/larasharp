namespace Larasharp.Framework.Validation;

/// <summary>Fluent builder for Laravel-style password complexity rules.</summary>
public sealed class PasswordRule
{
    private static readonly AsyncLocal<Action<PasswordRule>?> ScopedDefaults = new();
    private static volatile Action<PasswordRule>? globalDefaults;

    /// <summary>Minimum required character length (defaults to 8).</summary>
    public int MinLength { get; private set; } = 8;

    /// <summary>Requires at least one letter.</summary>
    public bool RequireLetters { get; private set; }

    /// <summary>Requires at least one uppercase letter and one lowercase letter.</summary>
    public bool RequireMixedCase { get; private set; }

    /// <summary>Requires at least one numeric digit.</summary>
    public bool RequireNumbers { get; private set; }

    /// <summary>Requires at least one symbol (non-letter, non-digit character).</summary>
    public bool RequireSymbols { get; private set; }

    /// <summary>Configures process-wide default password requirements used by <see cref="PasswordRules.Password{T}"/> when no callback is passed.</summary>
    public static void SetDefaults(Action<PasswordRule>? configure) => globalDefaults = configure;

    /// <summary>Overrides default password requirements for the current async execution flow (ideal for tests).</summary>
    public static IDisposable UseDefaults(Action<PasswordRule>? configure)
    {
        var previous = ScopedDefaults.Value;
        ScopedDefaults.Value = configure;
        return new DefaultsScope(previous);
    }

    /// <summary>Creates a <see cref="PasswordRule"/> initialized from scoped or global defaults.</summary>
    public static PasswordRule CreateDefault()
    {
        var rule = new PasswordRule();
        (ScopedDefaults.Value ?? globalDefaults)?.Invoke(rule);
        return rule;
    }

    /// <summary>Sets the minimum password length.</summary>
    public PasswordRule Min(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        MinLength = length;
        return this;
    }

    /// <summary>Requires at least one letter.</summary>
    public PasswordRule Letters()
    {
        RequireLetters = true;
        return this;
    }

    /// <summary>Requires both uppercase and lowercase letters.</summary>
    public PasswordRule MixedCase()
    {
        RequireMixedCase = true;
        return this;
    }

    /// <summary>Requires at least one digit.</summary>
    public PasswordRule Numbers()
    {
        RequireNumbers = true;
        return this;
    }

    /// <summary>Requires at least one symbol character.</summary>
    public PasswordRule Symbols()
    {
        RequireSymbols = true;
        return this;
    }

    private sealed class DefaultsScope(Action<PasswordRule>? previous) : IDisposable
    {
        public void Dispose() => ScopedDefaults.Value = previous;
    }
}
