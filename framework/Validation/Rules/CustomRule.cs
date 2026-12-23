using Larasharp.Framework.Validation.Contracts;

namespace Larasharp.Framework.Validation.Rules;

/// <summary>Descriptor wrapping an <see cref="ICustomRule"/> or custom callback.</summary>
public sealed class CustomRule : RuleDescriptor
{
    private readonly ICustomRule? rule;
    private readonly Action<string, object?, Action<string>>? syncCallback;
    private readonly Func<string, object?, Action<string>, CancellationToken, ValueTask>? asyncCallback;

    public CustomRule(ICustomRule rule)
        : base("custom")
    {
        this.rule = rule ?? throw new ArgumentNullException(nameof(rule));
    }

    public CustomRule(Action<string, object?, Action<string>> callback)
        : base("custom")
    {
        syncCallback = callback ?? throw new ArgumentNullException(nameof(callback));
    }

    public CustomRule(Func<string, object?, Action<string>, CancellationToken, ValueTask> callback)
        : base("custom")
    {
        asyncCallback = callback ?? throw new ArgumentNullException(nameof(callback));
    }

    /// <summary>Executes the underlying validation rule or callback.</summary>
    public ValueTask EvaluateAsync(string attribute, object? value, Action<string> fail, CancellationToken cancellationToken)
    {
        if (rule is not null)
        {
            return rule.ValidateAsync(attribute, value, fail, cancellationToken);
        }

        if (asyncCallback is not null)
        {
            return asyncCallback(attribute, value, fail, cancellationToken);
        }

        syncCallback!(attribute, value, fail);
        return ValueTask.CompletedTask;
    }
}
