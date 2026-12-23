namespace Larasharp.Framework.Validation.Contracts;

/// <summary>Custom Laravel-style validation rule that does not expose FluentValidation types.</summary>
public interface ICustomRule
{
    /// <summary>Validates <paramref name="value"/> for <paramref name="attribute"/>, calling <paramref name="fail"/> with an error message on failure.</summary>
    ValueTask ValidateAsync(string attribute, object? value, Action<string> fail, CancellationToken cancellationToken = default);
}
