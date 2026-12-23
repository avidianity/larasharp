namespace Larasharp.Framework.Validation.Rules;

/// <summary>Fluent builder for Laravel 13 <c>distinct</c> collection validation.</summary>
public sealed class DistinctRule() : RuleDescriptor("distinct")
{
    /// <summary>Uses strict type equality when checking duplicates.</summary>
    public bool StrictMode { get; private set; }

    /// <summary>Compares string items case-insensitively.</summary>
    public bool CaseInsensitive { get; private set; }

    /// <summary>Enables strict duplicate comparison.</summary>
    public DistinctRule Strict()
    {
        StrictMode = true;
        return this;
    }

    /// <summary>Enables case-insensitive duplicate comparison.</summary>
    public DistinctRule IgnoreCase()
    {
        CaseInsensitive = true;
        return this;
    }
}
