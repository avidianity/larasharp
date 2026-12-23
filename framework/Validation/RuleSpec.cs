using Larasharp.Framework.Validation.Contracts;
using Larasharp.Framework.Validation.Rules;
using System.Collections;
using System.Runtime.CompilerServices;

namespace Larasharp.Framework.Validation;

/// <summary>
/// Universal validation rule specification accepting Laravel pipe-delimited strings,
/// structured <c>Rule.*</c> descriptors, custom <see cref="ICustomRule"/> instances, or mixed arrays.
/// </summary>
[CollectionBuilder(typeof(RuleSpec), nameof(Create))]
public sealed class RuleSpec : IEnumerable<RuleSpec>
{
    private readonly RuleDescriptor[] rules;

    private RuleSpec(RuleDescriptor[] rules)
    {
        this.rules = rules;
    }

    /// <summary>Ordered structured rule descriptors represented by this specification.</summary>
    public IReadOnlyList<RuleDescriptor> Rules => rules;

    /// <summary>Creates a flattened <see cref="RuleSpec"/> from a collection expression.</summary>
    public static RuleSpec Create(ReadOnlySpan<RuleSpec> items)
    {
        var list = new List<RuleDescriptor>();
        foreach (var item in items)
        {
            if (item is not null)
            {
                list.AddRange(item.rules);
            }
        }

        return new RuleSpec([.. list]);
    }

    /// <summary>Creates a <see cref="RuleSpec"/> from a Laravel pipe-delimited rule string.</summary>
    public static RuleSpec FromString(string ruleString)
    {
        ArgumentNullException.ThrowIfNull(ruleString);
        var parsed = RuleParser.Parse(ruleString);
        var descriptors = new RuleDescriptor[parsed.Count];
        for (var i = 0; i < parsed.Count; i++)
        {
            var token = parsed[i];
            descriptors[i] = new NamedRule(token.Name, [.. token.Parameters.Cast<object?>()]);
        }

        return new RuleSpec(descriptors);
    }

    /// <summary>Creates a <see cref="RuleSpec"/> from a single structured <see cref="RuleDescriptor"/>.</summary>
    public static RuleSpec FromRuleDescriptor(RuleDescriptor rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return new RuleSpec([rule]);
    }

    /// <summary>Creates a <see cref="RuleSpec"/> from any <see cref="IRule"/> descriptor.</summary>
    public static RuleSpec FromRule(IRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule is RuleDescriptor descriptor
            ? new RuleSpec([descriptor])
            : new RuleSpec([new NamedRule(rule.Name)]);
    }

    /// <summary>Creates a <see cref="RuleSpec"/> from a custom <see cref="ICustomRule"/>.</summary>
    public static RuleSpec FromCustomRule(ICustomRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return new RuleSpec([new CustomRule(rule)]);
    }

    /// <summary>Creates a flattened <see cref="RuleSpec"/> from multiple <see cref="RuleSpec"/> entries.</summary>
    public static RuleSpec FromRuleSpecArray(params RuleSpec[] specs)
    {
        ArgumentNullException.ThrowIfNull(specs);
        return Create(specs.AsSpan());
    }

    /// <summary>Creates a flattened <see cref="RuleSpec"/> from multiple rule strings.</summary>
    public static RuleSpec FromStringArray(params string[] ruleStrings)
    {
        ArgumentNullException.ThrowIfNull(ruleStrings);
        var list = new List<RuleDescriptor>();
        foreach (var entry in ruleStrings)
        {
            if (entry is not null)
            {
                list.AddRange(FromString(entry).rules);
            }
        }

        return new RuleSpec([.. list]);
    }

    /// <summary>Creates a <see cref="RuleSpec"/> from an array of <see cref="RuleDescriptor"/> instances.</summary>
    public static RuleSpec FromRuleDescriptorArray(params RuleDescriptor[] descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        return new RuleSpec([.. descriptors.Where(static d => d is not null)]);
    }

    /// <summary>Creates a <see cref="RuleSpec"/> from an array of <see cref="IRule"/> instances.</summary>
    public static RuleSpec FromIRuleArray(params IRule[] descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        return new RuleSpec([.. descriptors
            .Where(static d => d is not null)
            .Select(static d => d is RuleDescriptor rd ? rd : new NamedRule(d.Name))]);
    }

    /// <summary>Implicitly converts a Laravel rule string to a <see cref="RuleSpec"/>.</summary>
    public static implicit operator RuleSpec(string ruleString) => FromString(ruleString);

    /// <summary>Implicitly converts a structured <see cref="RuleDescriptor"/> to a <see cref="RuleSpec"/>.</summary>
    public static implicit operator RuleSpec(RuleDescriptor rule) => FromRuleDescriptor(rule);

    /// <summary>Implicitly converts an array of <see cref="RuleSpec"/> items to a flattened <see cref="RuleSpec"/>.</summary>
    public static implicit operator RuleSpec(RuleSpec[] specs) => FromRuleSpecArray(specs);

    /// <summary>Implicitly converts an array of rule strings to a flattened <see cref="RuleSpec"/>.</summary>
    public static implicit operator RuleSpec(string[] ruleStrings) => FromStringArray(ruleStrings);

    /// <summary>Implicitly converts an array of <see cref="RuleDescriptor"/> items to a <see cref="RuleSpec"/>.</summary>
    public static implicit operator RuleSpec(RuleDescriptor[] descriptors) => FromRuleDescriptorArray(descriptors);

    /// <summary>Implicitly converts an array of <see cref="IRule"/> items to a <see cref="RuleSpec"/>.</summary>
    public static implicit operator RuleSpec(IRule[] descriptors) => FromIRuleArray(descriptors);

    /// <inheritdoc />
    public IEnumerator<RuleSpec> GetEnumerator()
    {
        foreach (var descriptor in rules)
        {
            yield return new RuleSpec([descriptor]);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
