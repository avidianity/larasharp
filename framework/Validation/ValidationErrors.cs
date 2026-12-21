using FluentValidation.Results;

namespace Larasharp.Framework.Validation;

/// <summary>Collects custom field errors added by <see cref="RequestValidatorBase{T}.AfterAsync"/> hooks.</summary>
public sealed class ValidationErrors
{
    private readonly List<ValidationFailure> failures;

    internal ValidationErrors(List<ValidationFailure> failures)
    {
        this.failures = failures;
    }

    /// <summary>Total number of recorded validation failures across rules and after-hooks.</summary>
    public int Count => failures.Count;

    /// <summary>True when at least one validation failure has been recorded.</summary>
    public bool Any => failures.Count > 0;

    /// <summary>Appends a validation error for <paramref name="field"/>.</summary>
    public void Add(string field, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        failures.Add(new ValidationFailure(field, message));
    }
}
