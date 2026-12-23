using Larasharp.Framework.Http.Exceptions;

namespace Larasharp.Framework.Validation;

/// <summary>Result of an ad-hoc <see cref="DynamicValidator.Make"/> validation run.</summary>
public sealed class ValidationResult
{
    private readonly Dictionary<string, object?> validated;

    internal ValidationResult(
        Dictionary<string, string[]> errors,
        Dictionary<string, object?> validated)
    {
        Errors = errors;
        this.validated = validated;
    }

    /// <summary>True when validation succeeded with zero errors.</summary>
    public bool IsValid => Errors.Count == 0;

    /// <summary>True when at least one validation error occurred.</summary>
    public bool Fails => Errors.Count > 0;

    /// <summary>Validation error messages grouped by field path.</summary>
    public IReadOnlyDictionary<string, string[]> Errors { get; }

    /// <summary>Returns a deep-copied validated payload containing only fields covered by rules with excluded fields stripped. Throws HTTP 422 when <see cref="Fails"/> is true.</summary>
    public IReadOnlyDictionary<string, object?> Validated()
    {
        if (Fails)
        {
            throw HttpException.Validation(Errors);
        }

        return (Dictionary<string, object?>)DynamicDataNormalizer.DeepCopy(validated)!;
    }
}
