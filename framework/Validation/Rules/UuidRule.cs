namespace Larasharp.Framework.Validation.Rules;

/// <summary>Fluent builder for Laravel 13 <c>uuid</c> validation.</summary>
public sealed class UuidRule() : RuleDescriptor("uuid")
{
    /// <summary>Optional RFC UUID version (1-8).</summary>
    public int? RequiredVersion { get; private set; }

    /// <summary>Requires a specific RFC UUID version (1-8).</summary>
    public UuidRule Version(int version)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(version, 8);
        RequiredVersion = version;
        return this;
    }
}
